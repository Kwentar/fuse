package node

import (
	"context"
	"crypto/rand"
	"fmt"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"fuse/internal/appinit"
	"fuse/internal/config"
	netstack "fuse/internal/network"
	"fuse/internal/securefs"
	"fuse/internal/server"
	"github.com/libp2p/go-libp2p/core/crypto"
	"github.com/libp2p/go-libp2p/core/peer"
	ma "github.com/multiformats/go-multiaddr"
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

func TestAcceptFirstRelayWhileRunning(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	sc := config.DefaultServer()
	sc.DataDir = filepath.Join(t.TempDir(), "server")
	sc.Listen = []string{"/ip4/127.0.0.1/tcp/0"}
	sc.AllowPrivate = true
	relay, err := server.Open(ctx, sc)
	if err != nil {
		t.Fatal(err)
	}
	defer relay.Close()
	address := relay.Host.Addrs()[0].String() + "/p2p/" + relay.Host.ID().String()
	alias := strings.Replace(address, "/ip4/127.0.0.1/", "/dns4/localhost/", 1)

	dir := filepath.Join(t.TempDir(), "client")
	cfg := config.DefaultClient()
	cfg.SmartRouting, cfg.AllowPrivate = true, true
	cfg.Relays, cfg.Bootstrap = nil, nil
	if _, err := appinit.Init(dir, cfg); err != nil {
		t.Fatal(err)
	}
	client, err := Open(ctx, dir, cfg)
	if err != nil {
		t.Fatal(err)
	}
	defer client.Close()
	id := client.Host.ID()
	if err := client.acceptRelays([]string{address, "broken"}); err == nil {
		t.Fatal("invalid invitation accepted")
	}
	saved, err := config.LoadClient(filepath.Join(dir, "config.json"))
	if err != nil || len(saved.Relays)+len(saved.Bootstrap)+len(client.Status().Config.Relays) != 0 {
		t.Fatal("partial write", err)
	}
	// A manually saved address is still missing from discovery until acceptance.
	if _, err := client.UpdateRelay(address, false, false); err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 2; i++ {
		if err := client.acceptRelays([]string{address, alias, address}); err != nil {
			t.Fatal(err)
		}
	}
	want := []string{address, alias}
	saved, err = config.LoadClient(filepath.Join(dir, "config.json"))
	live := client.Status().Config
	if err != nil || !slices.Equal(saved.Relays, want) || !slices.Equal(saved.Bootstrap, want) || !slices.Equal(live.Relays, want) || !slices.Equal(live.Bootstrap, want) {
		t.Fatal("invitation must activate both addresses once in both lists", err)
	}
	// Loopback circuit addresses are not publicly advertised. Dial the invited
	// server explicitly from a third host which knows no direct path to the client.
	key, _, err := crypto.GenerateEd25519Key(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	caller, err := netstack.NewHost(key, nil, nil, false, true)
	if err != nil {
		t.Fatal(err)
	}
	defer caller.Close()
	target := peer.AddrInfo{ID: id, Addrs: []ma.Multiaddr{ma.StringCast(address + "/p2p-circuit")}}
	for ctx.Err() == nil {
		if client.Status().Bootstrap == "connected" {
			if err = caller.Connect(ctx, target); err == nil {
				for _, conn := range caller.Network().ConnsToPeer(id) {
					if _, err := conn.RemoteMultiaddr().ValueForProtocol(ma.P_CIRCUIT); err == nil {
						return
					}
				}
			}
		}
		time.Sleep(250 * time.Millisecond)
	}
	t.Fatalf("new relay did not carry a circuit to the running client: %v", err)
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
