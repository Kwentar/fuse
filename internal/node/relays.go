package node

import (
	"errors"
	"fuse/internal/config"
	"fuse/internal/securefs"
	"path/filepath"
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

func (n *Node) UpdateRelay(address string, remove bool, bootstrap bool) ([]string, error) {
	if _, e := config.Peers([]string{address}); e != nil {
		return nil, errors.New("INVALID_RELAY: use /ip4/IP/tcp/PORT/p2p/PEER_ID or /dns4/HOST/tcp/PORT/p2p/PEER_ID")
	}
	n.relayMu.Lock()
	defer n.relayMu.Unlock()
	path := filepath.Join(n.dir, "config.json")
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
