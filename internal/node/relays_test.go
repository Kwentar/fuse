package node

import (
	"crypto/rand"
	"fmt"
	"fuse/internal/config"
	"fuse/internal/securefs"
	"path/filepath"
	"testing"

	"github.com/libp2p/go-libp2p/core/crypto"
	"github.com/libp2p/go-libp2p/core/peer"
)

func TestRelayConfiguration(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "profile")
	if e := securefs.EnsureDir(dir); e != nil {
		t.Fatal(e)
	}
	key, _, e := crypto.GenerateEd25519Key(rand.Reader)
	if e != nil {
		t.Fatal(e)
	}
	id, e := peer.IDFromPrivateKey(key)
	if e != nil {
		t.Fatal(e)
	}
	address := fmt.Sprintf("/dns4/relay.example/tcp/4001/p2p/%s", id)
	c := config.DefaultClient()
	c.Bootstrap = []string{address}
	if e = securefs.WriteJSON(filepath.Join(dir, "config.json"), c); e != nil {
		t.Fatal(e)
	}
	n := &Node{dir: dir}
	rows, e := n.UpdateRelay(address, false, true)
	if e != nil || len(rows) != 1 || rows[0] != address {
		t.Fatal(rows, e)
	}
	rows, e = n.UpdateRelay(address, false, false)
	if e != nil || len(rows) != 1 {
		t.Fatal("duplicate relay", rows, e)
	}
	stored, e := config.LoadClient(filepath.Join(dir, "config.json"))
	if e != nil || len(stored.Bootstrap) != 1 || len(stored.Relays) != 1 {
		t.Fatal("unrelated settings changed", stored, e)
	}
	if _, e = n.UpdateRelay("not-a-multiaddr", false, false); e == nil {
		t.Fatal("invalid relay accepted")
	}
	rows, e = n.UpdateRelay(address, true, true)
	if e != nil || len(rows) != 0 {
		t.Fatal(rows, e)
	}
	stored, e = config.LoadClient(filepath.Join(dir, "config.json"))
	if e != nil || len(stored.Bootstrap) != 0 || len(stored.Relays) != 0 {
		t.Fatal("remove damaged other settings", stored, e)
	}
}

func TestRelayHealth(t *testing.T) {
	ctx, a, b, _, _ := directPair(t)
	defer b.Close()
	server := a.Config.Relays[0]
	state, err := a.checkRelay(ctx, server)
	if err != nil || (state != "available" && state != "reserved") {
		t.Fatalf("running relay: %s %v", state, err)
	}
	client := ""
	for _, addr := range b.Host.Network().ListenAddresses() {
		candidate := addr.String() + "/p2p/" + b.Host.ID().String()
		if _, err := config.Peers([]string{candidate}); err == nil {
			client = candidate
			break
		}
	}
	if client == "" {
		t.Fatal("missing client TCP listener")
	}
	if state, err = a.checkRelay(ctx, client); err != nil || state != "unknown" {
		t.Fatalf("unsaved: %s %v", state, err)
	}
	if _, err = a.UpdateRelay(client, false, false); err != nil {
		t.Fatal(err)
	}
	if state, err = a.checkRelay(ctx, client); err != nil || state != "unsupported" {
		t.Fatalf("ordinary client: %s %v", state, err)
	}
	key, _, err := crypto.GenerateEd25519Key(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	other, err := peer.IDFromPrivateKey(key)
	if err != nil {
		t.Fatal(err)
	}
	wrongID := client[:len(client)-len(b.Host.ID().String())] + other.String()
	if _, err = a.UpdateRelay(wrongID, false, false); err != nil {
		t.Fatal(err)
	}
	if state, err = a.checkRelay(ctx, wrongID); err != nil || state != "unreachable" {
		t.Fatalf("TCP reachable but different Peer ID: %s %v", state, err)
	}
}
