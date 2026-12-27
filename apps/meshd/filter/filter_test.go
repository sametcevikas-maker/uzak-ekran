package filter

import (
	"encoding/binary"
	"net/netip"
	"testing"
	"time"
)

var (
	me    = netip.MustParseAddr("100.64.0.1")
	admin = netip.MustParseAddr("100.64.0.2")
	other = netip.MustParseAddr("100.64.0.3")
)

const (
	syn    = 0x02
	synAck = 0x12
	ack    = 0x10
)

func ip4(proto uint8, src, dst netip.Addr, l4 []byte) []byte {
	b := make([]byte, 20+len(l4))
	b[0] = 0x45
	binary.BigEndian.PutUint16(b[2:], uint16(len(b)))
	b[8] = 64
	b[9] = proto
	s, d := src.As4(), dst.As4()
	copy(b[12:], s[:])
	copy(b[16:], d[:])
	copy(b[20:], l4)
	return b
}

func ip6(next uint8, src, dst netip.Addr, l4 []byte) []byte {
	b := make([]byte, 40+len(l4))
	b[0] = 0x60
	binary.BigEndian.PutUint16(b[4:], uint16(len(l4)))
	b[6] = next
	b[7] = 64
	s, d := src.As16(), dst.As16()
	copy(b[8:], s[:])
	copy(b[24:], d[:])
	copy(b[40:], l4)
	return b
}

func tcp(sport, dport uint16, flags uint8) []byte {
	b := make([]byte, 20)
	binary.BigEndian.PutUint16(b[0:], sport)
	binary.BigEndian.PutUint16(b[2:], dport)
	b[12] = 5 << 4
	b[13] = flags
	return b
}

func udp(sport, dport uint16) []byte {
	b := make([]byte, 8)
	binary.BigEndian.PutUint16(b[0:], sport)
	binary.BigEndian.PutUint16(b[2:], dport)
	return b
}

func icmp(typ uint8, id uint16) []byte {
	b := make([]byte, 8)
	b[0] = typ
	binary.BigEndian.PutUint16(b[4:], id)
	return b
}

func newFilter() *Filter {
	f := New()
	f.SetRules([]Rule{
		{Accept: false, Src: []netip.Prefix{netip.PrefixFrom(admin, 32)}, Proto: "tcp", Ports: []PortRange{{23, 23}}},
		{Accept: true, Src: []netip.Prefix{netip.PrefixFrom(admin, 32)}, Proto: "tcp", Ports: []PortRange{{22, 22}, {8000, 8100}}},
		{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("100.64.0.0/10")}, Proto: "icmp"},
	})
	return f
}

func TestInboundRules(t *testing.T) {
	f := newFilter()
	cases := []struct {
		name string
		pkt  []byte
		want bool
	}{
		{"admin ssh syn", ip4(6, admin, me, tcp(40000, 22, syn)), true},
		{"admin port range", ip4(6, admin, me, tcp(40001, 8080, syn)), true},
		{"admin denied port", ip4(6, admin, me, tcp(40002, 23, syn)), false},
		{"admin other port", ip4(6, admin, me, tcp(40003, 80, syn)), false},
		{"other ssh", ip4(6, other, me, tcp(40004, 22, syn)), false},
		{"udp not allowed", ip4(17, admin, me, udp(5000, 22)), false},
		{"ping from mesh", ip4(1, other, me, icmp(8, 7)), true},
		{"unsolicited echo reply", ip4(1, other, me, icmp(0, 9)), false},
		{"icmp error", ip4(1, other, me, icmp(3, 0)), true},
		{"unsolicited ack", ip4(6, other, me, tcp(50000, 22, ack)), false},
		{"garbage", []byte{0x45, 0, 0}, false},
	}
	for _, c := range cases {
		if got := f.Inbound(c.pkt); got != c.want {
			t.Errorf("%s: got %v want %v", c.name, got, c.want)
		}
	}
	// The accepted SSH connection continues without SYN.
	if !f.Inbound(ip4(6, admin, me, tcp(40000, 22, ack))) {
		t.Error("established inbound connection dropped")
	}
}

func TestRepliesToOutboundFlows(t *testing.T) {
	f := New() // no rules: nothing new comes in
	if f.Inbound(ip4(6, other, me, tcp(80, 50000, synAck))) {
		t.Fatal("reply before request let in")
	}
	f.Outbound(ip4(6, me, other, tcp(50000, 80, syn)))
	f.Outbound(ip4(17, me, other, udp(5353, 53)))
	f.Outbound(ip4(1, me, other, icmp(8, 42)))
	for name, pkt := range map[string][]byte{
		"tcp reply":  ip4(6, other, me, tcp(80, 50000, synAck)),
		"udp reply":  ip4(17, other, me, udp(53, 5353)),
		"echo reply": ip4(1, other, me, icmp(0, 42)),
	} {
		if !f.Inbound(pkt) {
			t.Errorf("%s dropped", name)
		}
	}
	if f.Inbound(ip4(17, other, me, udp(53, 5354))) || f.Inbound(ip4(17, admin, me, udp(53, 5353))) {
		t.Error("reply to another flow let in")
	}
	// Flows expire.
	now := time.Now().Add(UDPTimeout + time.Second)
	f.now = func() time.Time { return now }
	if f.Inbound(ip4(17, other, me, udp(53, 5353))) {
		t.Error("expired flow let in")
	}
}

func TestIPv6AndFragments(t *testing.T) {
	me6, admin6 := netip.MustParseAddr("fd7a:7a6b:6d73::6440:1"), netip.MustParseAddr("fd7a:7a6b:6d73::6440:2")
	f := New()
	f.SetRules([]Rule{{Accept: true, Src: []netip.Prefix{netip.PrefixFrom(admin6, 128)}, Proto: "tcp", Ports: []PortRange{{22, 22}}}})
	if !f.Inbound(ip6(6, admin6, me6, tcp(1000, 22, syn))) || f.Inbound(ip6(6, admin6, me6, tcp(1000, 80, syn))) {
		t.Fatal("ipv6 rule")
	}
	// Fragment header with a non-zero offset: let through.
	frag := make([]byte, 8)
	frag[0] = 6
	binary.BigEndian.PutUint16(frag[2:], 8<<3)
	if !f.Inbound(ip6(44, admin6, me6, frag)) {
		t.Fatal("non-first ipv6 fragment dropped")
	}
	// First fragment carries the TCP header and is checked.
	first := append(make([]byte, 8), tcp(1000, 80, syn)...)
	first[0] = 6
	if f.Inbound(ip6(44, admin6, me6, first)) {
		t.Fatal("first fragment bypassed the rules")
	}
	// ICMPv6 echo matches an "icmp" rule.
	f.SetRules([]Rule{{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("::/0")}, Proto: "icmp"}})
	if !f.Inbound(ip6(58, admin6, me6, icmp(128, 1))) {
		t.Fatal("icmpv6 echo request")
	}
	// IPv4 non-first fragment.
	p := ip4(17, admin, me, nil)
	binary.BigEndian.PutUint16(p[6:], 100)
	if !f.Inbound(p) {
		t.Fatal("non-first ipv4 fragment dropped")
	}
}

func TestLongIPv6HeaderChainIsDropped(t *testing.T) {
	me6, admin6 := netip.MustParseAddr("fd7a:7a6b:6d73::6440:1"), netip.MustParseAddr("fd7a:7a6b:6d73::6440:2")
	f := New()
	f.SetRules([]Rule{
		{Accept: false, Src: []netip.Prefix{netip.MustParsePrefix("::/0")}, Proto: "tcp", Ports: []PortRange{{22, 22}}},
		{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("::/0")}},
	})
	chain := func(n int, l4 []byte) []byte {
		var b []byte
		for i := range n {
			next := byte(60)
			if i == n-1 {
				next = 6
			}
			b = append(b, next, 0, 0, 0, 0, 0, 0, 0)
		}
		return ip6(60, admin6, me6, append(b, l4...))
	}
	for _, n := range []int{1, 7, 9, 20} {
		if f.Inbound(chain(n, tcp(1000, 22, syn))) {
			t.Fatalf("%d destination-option headers bypassed the deny rule", n)
		}
	}
	if !f.Inbound(chain(2, tcp(1000, 80, syn))) {
		t.Fatal("short chain to an allowed port dropped")
	}
}

func TestPeerCannotCrowdOutOwnFlows(t *testing.T) {
	oldIn, oldPer := MaxInboundFlows, MaxInboundPerSource
	MaxInboundFlows, MaxInboundPerSource = 100, 10
	defer func() { MaxInboundFlows, MaxInboundPerSource = oldIn, oldPer }()
	f := New()
	f.SetRules([]Rule{{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("100.64.0.0/10")}, Proto: "udp", Ports: []PortRange{{53, 53}}}})
	f.Outbound(ip4(17, me, other, udp(5353, 53)))
	accepted := 0
	for i := range 50 {
		if f.Inbound(ip4(17, admin, me, udp(uint16(2000+i), 53))) {
			accepted++
		}
	}
	if accepted != 10 {
		t.Fatalf("one source got %d inbound flows", accepted)
	}
	if !f.Inbound(ip4(17, other, me, udp(53, 5353))) {
		t.Fatal("own flow's reply dropped")
	}
	if !f.Inbound(ip4(17, other, me, udp(4000, 53))) {
		t.Fatal("another peer starved")
	}
}

func TestFlowTableIsBounded(t *testing.T) {
	old := MaxFlows
	MaxFlows = 10
	defer func() { MaxFlows = old }()
	f := New()
	for i := range 50 {
		f.Outbound(ip4(17, me, other, udp(uint16(1000+i), 53)))
	}
	if len(f.flows) > 10 {
		t.Fatalf("%d flows", len(f.flows))
	}
}

func TestOnlyOwnAddresses(t *testing.T) {
	f := New()
	f.SetRules([]Rule{{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("100.64.0.0/10")}}})
	f.SetLocal([]netip.Prefix{netip.PrefixFrom(me, 32)})
	container := netip.MustParseAddr("172.18.0.2")
	if !f.Inbound(ip4(protoTCP, admin, me, tcp(1000, 3389, syn))) {
		t.Error("a packet to this node was dropped")
	}
	if f.Inbound(ip4(protoTCP, admin, container, tcp(1000, 8080, syn))) {
		t.Error("a packet to a container behind this node got through")
	}
	fragment := ip4(protoUDP, admin, container, udp(1000, 53))
	fragment[7] = 1 // offset
	if f.Inbound(fragment) {
		t.Error("a fragment to a container behind this node got through")
	}
}
