package node

import (
	"context"
	"errors"
	"fuse/internal/config"
	"fuse/internal/securefs"
	"github.com/libp2p/go-libp2p/core/network"
	relayproto "github.com/libp2p/go-libp2p/p2p/protocol/circuitv2/proto"
	"github.com/libp2p/go-libp2p/p2p/protocol/ping"
	ma "github.com/multiformats/go-multiaddr"
	"path/filepath"
	"slices"
	"time"
)

// Relays returns the persisted client relay list. The running libp2p host is
// intentionally not mutated: new reservations are made after a clean restart.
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
