package main

import (
	"net/netip"
	"testing"
	"time"

	"uzek.local/meshd/engine"
)

func TestAgo(t *testing.T) {
	for _, c := range []struct {
		d    time.Duration
		want string
	}{
		{0, "0 sn"},
		{999 * time.Millisecond, "0 sn"},
		{59 * time.Second, "59 sn"},
		{time.Minute, "1 dk"},
		{59*time.Minute + 59*time.Second, "59 dk"},
		{time.Hour, "1 sa"},
		{49 * time.Hour, "49 sa"},
	} {
		if got := ago(c.d); got != c.want {
			t.Errorf("ago(%v) = %q, want %q", c.d, got, c.want)
		}
	}
}

func TestBytesStr(t *testing.T) {
	for _, c := range []struct {
		n    uint64
		want string
	}{
		{0, "0 B"},
		{1023, "1023 B"},
		{1024, "1.0 KB"},
		{1536, "1.5 KB"},
		{1024*1024 - 1, "1024.0 KB"},
		{1 << 20, "1.0 MB"},
		{1 << 30, "1.0 GB"},
		{1 << 40, "1.0 TB"},
		{^uint64(0), "16.0 EB"},
	} {
		if got := bytesStr(c.n); got != c.want {
			t.Errorf("bytesStr(%d) = %q, want %q", c.n, got, c.want)
		}
	}
}

func TestPeerAddr(t *testing.T) {
	if got := peerAddr(engine.PeerStatus{}); got != "" {
		t.Fatalf("no allowed IPs: got %q", got)
	}
	p := engine.PeerStatus{AllowedIPs: []netip.Prefix{
		netip.MustParsePrefix("100.64.0.2/32"),
		netip.MustParsePrefix("10.0.0.0/24"),
	}}
	if got := peerAddr(p); got != "100.64.0.2" {
		t.Fatalf("got %q, want first allowed IP 100.64.0.2", got)
	}
	p6 := engine.PeerStatus{AllowedIPs: []netip.Prefix{netip.MustParsePrefix("fd7a:115c:a1e0::1/128")}}
	if got := peerAddr(p6); got != "fd7a:115c:a1e0::1" {
		t.Fatalf("got %q", got)
	}
}

// clean must stop a hostile node name from moving the cursor, recolouring
// the terminal or reversing text in meshctl's output.
func TestClean(t *testing.T) {
	for _, c := range []struct{ in, want string }{
		{"abc", "abc"},
		{"", ""},
		{"a\nb", "a?b"},
		{"a\tb\r", "a?b?"},
		{"\x1b[31m", "?[31m"},
		{"x\u202ey", "x?y"},
		{"x\u2066y\u2069", "x?y?"},
		{"\u0085", "?"},
		{"çşğüİı", "çşğüİı"},
		{"pc-1 (ev)", "pc-1 (ev)"},
	} {
		if got := clean(c.in); got != c.want {
			t.Errorf("clean(%q) = %q, want %q", c.in, got, c.want)
		}
	}
}
