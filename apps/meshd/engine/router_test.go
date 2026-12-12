package engine

import (
	"net/netip"
	"slices"
	"sync"
	"testing"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/key"
)

type fakeRouter struct {
	mu     sync.Mutex
	addrs  []netip.Prefix
	routes []netip.Prefix
	calls  int
	closed bool
}

func (r *fakeRouter) Set(addrs, routes []netip.Prefix) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.addrs, r.routes = addrs, routes
	r.calls++
	return nil
}

func (r *fakeRouter) Close() error {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.closed = true
	return nil
}

func TestRouterGetsAddressesAndPeerRoutes(t *testing.T) {
	addr := netip.MustParsePrefix("100.64.0.1/32")
	tdev, _, err := netstack.CreateNetTUN([]netip.Addr{addr.Addr()}, nil, DefaultMTU)
	if err != nil {
		t.Fatal(err)
	}
	r := &fakeRouter{}
	e, err := New(Config{
		PrivateKey: key.NewPrivate(),
		DiscoKey:   key.NewPrivate(),
		Addresses:  []netip.Prefix{addr},
		HomeDERP:   "ws://127.0.0.1:1/derp",
		Router:     r,
	}, tdev)
	if err != nil {
		t.Fatal(err)
	}
	if !slices.Equal(r.addrs, []netip.Prefix{addr}) || len(r.routes) != 0 {
		t.Fatalf("after start: addrs %v routes %v", r.addrs, r.routes)
	}

	peer := func(ips ...string) Peer {
		p := Peer{NodeKey: key.NewPrivate().Public(), DiscoKey: key.NewPrivate().Public()}
		for _, ip := range ips {
			p.AllowedIPs = append(p.AllowedIPs, netip.MustParsePrefix(ip))
		}
		return p
	}
	p1 := peer("100.64.0.3/32", "fd7a:7a6b:6d73::6440:3/128")
	p2 := peer("100.64.0.2/32")
	if err := e.SetPeers([]Peer{p1, p2}); err != nil {
		t.Fatal(err)
	}
	want := []netip.Prefix{
		netip.MustParsePrefix("100.64.0.2/32"),
		netip.MustParsePrefix("100.64.0.3/32"),
		netip.MustParsePrefix("fd7a:7a6b:6d73::6440:3/128"),
	}
	if !slices.Equal(r.routes, want) {
		t.Fatalf("routes %v, want %v", r.routes, want)
	}

	// Same peers in another order: no new router call.
	calls := r.calls
	if err := e.SetPeers([]Peer{p2, p1}); err != nil {
		t.Fatal(err)
	}
	if r.calls != calls {
		t.Fatalf("router called again for an unchanged peer set")
	}

	if err := e.SetPeers([]Peer{p2}); err != nil {
		t.Fatal(err)
	}
	if !slices.Equal(r.routes, want[:1]) {
		t.Fatalf("after removing a peer: routes %v", r.routes)
	}

	e.Close()
	if !r.closed {
		t.Fatal("router not closed with the engine")
	}
}
