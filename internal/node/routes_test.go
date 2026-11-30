package node

import (
	"github.com/libp2p/go-libp2p/core/peer"
	ma "github.com/multiformats/go-multiaddr"
	manet "github.com/multiformats/go-multiaddr/net"
	"net"
	"testing"
	"time"
)

func TestManualLANConnect(t *testing.T) {
	ctx, a, b, _, _ := testPair(t, true)
	defer b.Close()
	peerID := b.Host.ID()
	addresses, err := b.Host.Network().InterfaceListenAddresses()
	if err != nil {
		t.Fatal(err)
	}
	var target string
	for _, addr := range addresses {
		if sameLAN(addr) {
			_, target, err = manet.DialArgs(addr)
			if err != nil {
				t.Fatal(err)
			}
			break
		}
	}
	if target == "" {
		t.Skip("requires a private LAN interface")
	}
	if err := a.connectLAN(ctx, peerID, target); err == nil || err.Error() != "CONTACT_NOT_FOUND" {
		t.Fatal("unknown contact", err)
	}
	if err := a.AddContact(peerID, "receiver"); err != nil {
		t.Fatal(err)
	}
	for _, invalid := range []string{"example.test:443", "127.0.0.1:80", "1.1.1.1:80", "[::1]:80", "invalid", "127.0.0.1:0"} {
		if err := a.connectLAN(ctx, peerID, invalid); err == nil || err.Error() != "INVALID_LAN_ADDRESS" {
			t.Fatal(invalid, err)
		}
	}
	if err := a.connectLAN(ctx, peerID, target); err == nil || err.Error() != "LAN_ROUTE_NOT_CONFIRMED" {
		t.Fatal("remote did not authorize the route", err)
	}
	if a.Status().Routes[peerID.String()].Stage == "connected" {
		t.Fatal("unconfirmed route marked connected")
	}
	if err := b.AddContact(a.Host.ID(), "sender"); err != nil {
		t.Fatal(err)
	}
	if err := a.connectLAN(ctx, peerID, target); err != nil {
		t.Fatal(err)
	}
	want := RouteState{Stage: "connected", Route: "lan"}
	until := time.Now().Add(time.Second)
	for b.Status().Routes[a.Host.ID().String()] != want && time.Now().Before(until) {
		time.Sleep(10 * time.Millisecond)
	}
	if a.Status().Routes[peerID.String()] != want || b.Status().Routes[a.Host.ID().String()] != want {
		t.Fatal("route not established on both sides")
	}
}

func TestRouteListenersUseProvidedAndroidInterfaces(t *testing.T) {
	listeners := []ma.Multiaddr{ma.StringCast("/ip4/0.0.0.0/tcp/50123")}
	addresses := []net.Addr{
		&net.IPNet{IP: net.ParseIP("127.0.0.1"), Mask: net.CIDRMask(8, 32)},
		&net.IPNet{IP: net.ParseIP("192.168.1.50"), Mask: net.CIDRMask(24, 32)},
	}
	got := resolveRouteListeners(listeners, addresses)
	if len(got) != 1 || got[0].String() != "/ip4/192.168.1.50/tcp/50123" {
		t.Fatal(got)
	}
	if got = resolveRouteListeners(listeners, nil); len(got) != 0 {
		t.Fatal("unexpected host-interface fallback", got)
	}
}

func TestSmartRoutingPrefersLAN(t *testing.T) {
	ctx, a, b, _, _ := testPair(t, true)
	defer b.Close()
	if e := a.AddContact(b.Host.ID(), "B"); e != nil {
		t.Fatal(e)
	}
	if e := b.AddContact(a.Host.ID(), "A"); e != nil {
		t.Fatal(e)
	}
	addresses, _ := b.Host.Network().InterfaceListenAddresses()
	hasLAN := false
	for _, addr := range addresses {
		if sameLAN(addr) {
			hasLAN = true
		}
	}
	if !hasLAN {
		t.Skip("requires a private LAN interface")
	}
	a.HandlePeerFound(peer.AddrInfo{ID: b.Host.ID(), Addrs: addresses})
	// A recent relay fallback must not hide a subsequently discovered LAN peer.
	a.routeMu.Lock()
	a.routeChecked[b.Host.ID()] = time.Now()
	a.routeMu.Unlock()
	stream, route, e := a.smartStream(ctx, b.Host.ID(), fileProtocol)
	if e != nil {
		t.Fatal(e)
	}
	defer stream.Close()
	if route != "lan" {
		t.Fatalf("expected LAN, got %s", route)
	}
	status := a.Status().Routes[b.Host.ID().String()]
	if status.Route != "lan" || status.Stage != "connected" {
		t.Fatal(status)
	}
	a.Host.Network().ClosePeer(b.Host.ID())
	if a.Status().Routes[b.Host.ID().String()].Stage != "disconnected" {
		t.Fatal("stale connected status")
	}
}
