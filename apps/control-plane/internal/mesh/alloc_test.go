package mesh

import (
	"net/netip"
	"testing"
)

func TestAllocatorSequentialAndRequested(t *testing.T) {
	a, err := newAllocator(DefaultIPv4Prefix, DefaultIPv6Prefix)
	if err != nil {
		t.Fatal(err)
	}
	ip1, _ := a.assign("a", nil)
	ip2, _ := a.assign("b", nil)
	if ip1 != netip.MustParseAddr("100.64.0.1") || ip2 != netip.MustParseAddr("100.64.0.2") {
		t.Fatalf("got %v %v", ip1, ip2)
	}
	// A free requested address is kept; a taken one is not.
	want := netip.MustParseAddr("100.70.1.2")
	if ip, _ := a.assign("c", []netip.Addr{want}); ip != want {
		t.Fatalf("requested: got %v", ip)
	}
	if ip, _ := a.assign("d", []netip.Addr{want}); ip == want {
		t.Fatal("taken address handed out twice")
	}
	// Outside the range, .0 and .255 are refused.
	for _, bad := range []string{"10.0.0.1", "100.64.1.0", "100.64.1.255", "100.100.100.100"} {
		if ip, _ := a.assign("e", []netip.Addr{netip.MustParseAddr(bad)}); ip.String() == bad {
			t.Fatalf("%s handed out", bad)
		}
	}
	a.release("c", want)
	if ip, _ := a.assign("f", []netip.Addr{want}); ip != want {
		t.Fatalf("released address not reused: %v", ip)
	}
	if got := a.ipv6For(netip.MustParseAddr("100.64.0.1")); got != netip.MustParseAddr("fd7a:7a6b:6d73::6440:1") {
		t.Fatalf("ipv6For: %v", got)
	}
}

func TestAllocatorSkipsDotZeroAndExhausts(t *testing.T) {
	a, err := newAllocator(netip.MustParsePrefix("10.9.0.248/29"), DefaultIPv6Prefix)
	if err != nil {
		t.Fatal(err)
	}
	seen := map[netip.Addr]bool{}
	for i := 0; ; i++ {
		ip, err := a.assign(string(rune('a'+i)), nil)
		if err == ErrPoolExhausted {
			break
		}
		if err != nil || seen[ip] {
			t.Fatalf("assign %d: %v %v", i, ip, err)
		}
		seen[ip] = true
		if i > 10 {
			t.Fatal("pool never exhausted")
		}
	}
	// .248 is the prefix address and .255 the last: 6 usable.
	if len(seen) != 6 {
		t.Fatalf("got %d addresses: %v", len(seen), seen)
	}
}
