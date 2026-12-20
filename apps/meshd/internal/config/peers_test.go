package config

import (
	"net/netip"
	"strings"
	"testing"

	"uzek.local/derp/key"
)

func TestPrefixes(t *testing.T) {
	got, err := (&Config{Addresses: []string{"100.64.0.1/32", "100.64.0.2", "fd7a:115c:a1e0::1", "10.0.0.0/8"}}).Prefixes()
	if err != nil {
		t.Fatal(err)
	}
	want := []string{"100.64.0.1/32", "100.64.0.2/32", "fd7a:115c:a1e0::1/128", "10.0.0.0/8"}
	if len(got) != len(want) {
		t.Fatalf("got %v", got)
	}
	for i := range want {
		if got[i].String() != want[i] {
			t.Errorf("[%d] = %v, want %s", i, got[i], want[i])
		}
	}

	if got, err := (&Config{}).Prefixes(); err != nil || len(got) != 0 {
		t.Fatalf("empty: %v, %v", got, err)
	}
	for _, bad := range []string{"bozuk", "10.0.0.0/33", "100.64.0.1/", ""} {
		if _, err := (&Config{Addresses: []string{"100.64.0.1", bad}}).Prefixes(); err == nil {
			t.Errorf("%q accepted", bad)
		}
	}
}

func goodPeer(name string) PeerConfig {
	return PeerConfig{
		Name:       name,
		PublicKey:  key.NewPrivate().Public().String(),
		DiscoKey:   key.NewPrivate().Public().String(),
		AllowedIPs: []string{"100.64.0.2/32", "100.64.0.3"},
		DERPURL:    "https://derp.example/derp",
		Endpoints:  []string{"192.0.2.10:41641", "[fd7a::1]:41641"},
	}
}

func TestParsePeers(t *testing.T) {
	p := goodPeer("b")
	got, err := (&Config{Peers: []PeerConfig{p}}).ParsePeers()
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 1 {
		t.Fatalf("got %d peers", len(got))
	}
	g := got[0]
	if g.Name != "b" || g.PublicKey.String() != p.PublicKey || g.DiscoKey.String() != p.DiscoKey || g.DERPURL != p.DERPURL {
		t.Fatalf("got %+v", g)
	}
	if len(g.AllowedIPs) != 2 || g.AllowedIPs[1] != netip.MustParsePrefix("100.64.0.3/32") {
		t.Fatalf("allowed ips %v", g.AllowedIPs)
	}
	if len(g.Endpoints) != 2 || g.Endpoints[1] != netip.MustParseAddrPort("[fd7a::1]:41641") {
		t.Fatalf("endpoints %v", g.Endpoints)
	}

	if got, err := (&Config{}).ParsePeers(); err != nil || len(got) != 0 {
		t.Fatalf("no peers: %v, %v", got, err)
	}
}

// Errors name the peer's index and field, so a mistake in a long config is
// easy to find.
func TestParsePeersErrors(t *testing.T) {
	cases := []struct {
		field string
		spoil func(*PeerConfig)
	}{
		{"peers[1].public_key", func(p *PeerConfig) { p.PublicKey = "x" }},
		{"peers[1].disco_key", func(p *PeerConfig) { p.DiscoKey = "" }},
		{"peers[1].allowed_ips", func(p *PeerConfig) { p.AllowedIPs = []string{"100.64.0.0/40"} }},
		{"peers[1].endpoints", func(p *PeerConfig) { p.Endpoints = []string{"1.2.3.4"} }},
		{"peers[1].endpoints", func(p *PeerConfig) { p.Endpoints = []string{"1.2.3.4:99999"} }},
	}
	for _, tc := range cases {
		bad := goodPeer("bad")
		tc.spoil(&bad)
		_, err := (&Config{Peers: []PeerConfig{goodPeer("a"), bad}}).ParsePeers()
		if err == nil || !strings.Contains(err.Error(), tc.field) {
			t.Errorf("want an error naming %s, got %v", tc.field, err)
		}
	}
}
