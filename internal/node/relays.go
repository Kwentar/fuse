package node

import (
	"context"
	"encoding/json"
	"errors"
	"math/rand/v2"
	"path/filepath"
	"slices"
	"time"

	"fuse/internal/config"
	"fuse/internal/securefs"
	"github.com/libp2p/go-libp2p/core/network"
	"github.com/libp2p/go-libp2p/core/peer"
	relayproto "github.com/libp2p/go-libp2p/p2p/protocol/circuitv2/proto"
	"github.com/libp2p/go-libp2p/p2p/protocol/ping"
	ma "github.com/multiformats/go-multiaddr"
)

// Relays returns the persisted client relay list.
func (n *Node) Relays() ([]string, error) {
	c, e := config.LoadClient(filepath.Join(n.dir, "config.json"))
	if e != nil {
		return nil, e
	}
	return append([]string{}, c.Relays...), nil
}

// Check only saved servers, including newly added ones awaiting a restart.
func (n *Node) checkRelay(ctx context.Context, address string) (string, error) {
	saved, err := n.Relays()
	if err != nil {
		return "", err
	}
	if !slices.Contains(saved, address) {
		return "unknown", nil
	}
	peers, err := config.Peers([]string{address})
	if err != nil {
		return "", err
	}
	p := peers[0]
	ctx, cancel := context.WithTimeout(network.WithForceDirectDial(ctx, "relay-health"), 4*time.Second)
	defer cancel()
	if err = n.Host.Connect(ctx, p); err != nil {
		return "unreachable", nil
	}
	if protocols, _ := n.Host.Peerstore().SupportsProtocols(p.ID, ping.ID); len(protocols) > 0 {
		result, ok := <-ping.Ping(ctx, n.Host, p.ID)
		if !ok || result.Error != nil {
			return "unreachable", nil
		}
	}
	for _, addr := range n.Host.Addrs() {
		relay, _ := addr.ValueForProtocol(ma.P_P2P)
		if _, err := addr.ValueForProtocol(ma.P_CIRCUIT); err == nil && relay == p.ID.String() {
			return "reserved", nil
		}
	}
	supported, err := n.Host.Peerstore().SupportsProtocols(p.ID, relayproto.ProtoIDv2Hop)
	if err != nil {
		return "unknown", err
	}
	if len(supported) > 0 {
		return "available", nil
	}
	return "unsupported", nil
}

func (n *Node) UpdateRelay(address string, remove bool, bootstrap bool) ([]string, error) {
	n.relayMu.Lock()
	defer n.relayMu.Unlock()
	return UpdateRelayConfig(n.dir, address, remove, bootstrap)
}

// UpdateRelayConfig is called with either the running node's relay mutex or the offline profile lock held.
func UpdateRelayConfig(dir, address string, remove bool, bootstrap bool) ([]string, error) {
	if _, e := config.Peers([]string{address}); e != nil {
		return nil, errors.New("INVALID_RELAY: use /ip4/IP/tcp/PORT/p2p/PEER_ID or /dns4/HOST/tcp/PORT/p2p/PEER_ID")
	}
	path := filepath.Join(dir, "config.json")
	c, e := config.LoadClient(path)
	if e != nil {
		return nil, e
	}
	c.Relays = updateAddressList(c.Relays, address, remove)
	if bootstrap {
		c.Bootstrap = updateAddressList(c.Bootstrap, address, remove)
	}
	if e = c.Validate(); e != nil {
		return nil, e
	}
	if e = securefs.WriteJSON(path, c); e != nil {
		return nil, e
	}
	return append([]string{}, c.Relays...), nil
}

// Readers keep immutable snapshots. Manual settings are applied on restart;
// accepting a chat invitation activates only the addresses in that message.
func (n *Node) activeInfrastructure() (relays, bootstrap []string) {
	n.relayMu.Lock()
	defer n.relayMu.Unlock()
	return n.liveRelays, n.liveBootstrap
}

func (n *Node) bootstrapPeers() []peer.AddrInfo {
	_, saved := n.activeInfrastructure()
	peers, _ := config.Peers(appendAddresses(saved, n.Cache.Infrastructure()))
	return peers
}

func (n *Node) relayCandidates(_ context.Context, limit int) <-chan peer.AddrInfo {
	saved, _ := n.activeInfrastructure()
	peers, _ := config.Peers(saved)
	if len(peers) > limit {
		rand.Shuffle(len(peers), func(i, j int) { peers[i], peers[j] = peers[j], peers[i] })
		peers = peers[:limit]
	}
	out := make(chan peer.AddrInfo, len(peers))
	for _, p := range peers {
		out <- p
	}
	close(out)
	return out
}

func appendAddresses(existing, incoming []string) []string {
	result := slices.Clone(existing)
	for _, address := range incoming {
		if !slices.Contains(result, address) {
			result = append(result, address)
		}
	}
	return result
}

// Save the complete invitation in one profile transaction before using it.
func AcceptRelayConfig(dir string, addresses []string) error {
	if len(addresses) == 0 {
		return errors.New("EMPTY_RELAY_INVITATION")
	}
	if _, err := config.Peers(addresses); err != nil {
		return errors.New("INVALID_RELAY")
	}
	path := filepath.Join(dir, "config.json")
	c, err := config.LoadClient(path)
	if err != nil {
		return err
	}
	relays, bootstrap := appendAddresses(c.Relays, addresses), appendAddresses(c.Bootstrap, addresses)
	if len(relays) == len(c.Relays) && len(bootstrap) == len(c.Bootstrap) {
		return nil
	}
	c.Relays, c.Bootstrap = relays, bootstrap
	b, err := json.MarshalIndent(c, "", "  ")
	if err != nil {
		return err
	}
	if len(b)+1 > 64<<10 {
		return errors.New("Список серверов не помещается в профиль")
	}
	return securefs.AtomicWrite(path, append(b, '\n'))
}

func (n *Node) acceptRelays(addresses []string) error {
	n.relayMu.Lock()
	defer n.relayMu.Unlock()
	if err := AcceptRelayConfig(n.dir, addresses); err != nil {
		return err
	}
	relays, bootstrap := appendAddresses(n.liveRelays, addresses), appendAddresses(n.liveBootstrap, addresses)
	if len(relays) != len(n.liveRelays) || len(bootstrap) != len(n.liveBootstrap) {
		n.liveRelays, n.liveBootstrap = relays, bootstrap
		select {
		case n.infraChanged <- struct{}{}:
		default:
		}
	}
	return nil
}

func updateAddressList(rows []string, address string, remove bool) []string {
	out := make([]string, 0, len(rows)+1)
	found := false
	for _, current := range rows {
		if current == address {
			found = true
			if remove {
				continue
			}
		}
		out = append(out, current)
	}
	if !remove && !found {
		out = append(out, address)
	}
	return out
}
