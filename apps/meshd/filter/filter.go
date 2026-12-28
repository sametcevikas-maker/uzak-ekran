// Package filter enforces the control plane's ACL on the receiving node.
//
// Packets the node sends are never blocked; they open a flow, and replies
// to a flow are let in. A packet from a peer that starts something new (a
// TCP SYN, a UDP datagram, an ICMP echo request) is checked against the
// rules in order; the first matching rule decides, and with no match it
// is dropped. ICMP errors and non-first fragments are let in so that path
// MTU discovery and fragmented replies keep working.
package filter

import (
	"encoding/binary"
	"net/netip"
	"slices"
	"sync"
	"sync/atomic"
	"time"
)

// IP protocol numbers.
const (
	protoICMP   = 1
	protoTCP    = 6
	protoUDP    = 17
	protoICMPv6 = 58
)

// Flow lifetimes after the last packet.
var (
	TCPTimeout  = 10 * time.Minute
	UDPTimeout  = 2 * time.Minute
	ICMPTimeout = 30 * time.Second
	// MaxFlows bounds the flows this node started.
	MaxFlows = 65536
	// MaxInboundFlows bounds the flows peers started, in total and per
	// source address, so that a peer cannot crowd out the node's own
	// flows or another peer's.
	MaxInboundFlows     = 32768
	MaxInboundPerSource = 4096
)

// PortRange is an inclusive port range.
type PortRange struct{ First, Last uint16 }

// Rule is one ACL entry for packets towards this node.
type Rule struct {
	Accept bool
	Src    []netip.Prefix
	// Proto is "tcp", "udp", "icmp" or "" (any).
	Proto string
	// Ports are destination ports; empty matches every port.
	Ports []PortRange
}

type compiledRule struct {
	accept bool
	src    []netip.Prefix
	proto  uint8 // 0: any; protoICMP covers ICMPv6 too
	ports  []PortRange
}

type flowKey struct {
	proto  uint8
	local  netip.AddrPort
	remote netip.AddrPort
}

// Filter is safe for concurrent use.
type Filter struct {
	rules atomic.Pointer[[]compiledRule]
	local atomic.Pointer[[]netip.Prefix] // nil: any

	mu        sync.Mutex
	flows     map[flowKey]time.Time // flows this node started -> expiry
	inFlows   map[flowKey]time.Time // flows peers started -> expiry
	perSrc    map[netip.Addr]int    // inFlows per remote address
	lastPrune time.Time
	lastForce time.Time
	now       func() time.Time

	// Counters.
	Accepted atomic.Uint64 // new inbound flows a rule accepted
	Dropped  atomic.Uint64 // inbound packets dropped
}

// New returns a Filter that drops every new inbound flow until SetRules.
func New() *Filter {
	f := &Filter{flows: make(map[flowKey]time.Time), inFlows: make(map[flowKey]time.Time), perSrc: make(map[netip.Addr]int), now: time.Now}
	f.rules.Store(&[]compiledRule{})
	return f
}

// SetRules replaces the rules. Established flows stay open.
func (f *Filter) SetRules(rules []Rule) {
	out := make([]compiledRule, 0, len(rules))
	for _, r := range rules {
		c := compiledRule{accept: r.Accept, src: r.Src, ports: r.Ports}
		switch r.Proto {
		case "tcp":
			c.proto = protoTCP
		case "udp":
			c.proto = protoUDP
		case "icmp":
			c.proto = protoICMP
		case "":
		default:
			continue // unknown protocol: never matches
		}
		out = append(out, c)
	}
	f.rules.Store(&out)
}

// SetLocal says which addresses are this node's. A packet from a peer to any
// other one is dropped: a machine that forwards (Docker turns that on) would
// pass it on, for example to its containers.
func (f *Filter) SetLocal(addrs []netip.Prefix) {
	addrs = slices.Clone(addrs)
	f.local.Store(&addrs)
}

// packet is the part of an IP packet the filter looks at.
type packet struct {
	proto    uint8
	src, dst netip.Addr
	sport    uint16
	dport    uint16
	hasPorts bool
	tcpFlags uint8
	icmpType uint8
	fragment bool // not the first fragment: no transport header
	ok       bool
}

func parse(b []byte) (p packet) {
	if len(b) < 1 {
		return
	}
	var l4 []byte
	switch b[0] >> 4 {
	case 4:
		if len(b) < 20 {
			return
		}
		ihl := int(b[0]&0x0f) * 4
		if ihl < 20 || len(b) < ihl {
			return
		}
		p.proto = b[9]
		p.src = netip.AddrFrom4([4]byte(b[12:16]))
		p.dst = netip.AddrFrom4([4]byte(b[16:20]))
		if binary.BigEndian.Uint16(b[6:8])&0x1fff != 0 {
			p.fragment, p.ok = true, true
			return
		}
		l4 = b[ihl:]
	case 6:
		if len(b) < 40 {
			return
		}
		p.src = netip.AddrFrom16([16]byte(b[8:24]))
		p.dst = netip.AddrFrom16([16]byte(b[24:40]))
		next, rest := b[6], b[40:]
		// Walk the extension headers that can precede the transport. A
		// chain longer than that, or one ending in a header we cannot
		// walk, is dropped (p.ok stays false).
		for range 8 {
			switch next {
			case 0, 43, 60: // hop-by-hop, routing, destination options
				if len(rest) < 8 {
					return
				}
				n := (int(rest[1]) + 1) * 8
				if len(rest) < n {
					return
				}
				next, rest = rest[0], rest[n:]
				continue
			case 51: // authentication header
				if len(rest) < 8 {
					return
				}
				n := (int(rest[1]) + 2) * 4
				if len(rest) < n {
					return
				}
				next, rest = rest[0], rest[n:]
				continue
			case 44: // fragment
				if len(rest) < 8 {
					return
				}
				if binary.BigEndian.Uint16(rest[2:4])&0xfff8 != 0 {
					p.proto, p.fragment, p.ok = rest[0], true, true
					return
				}
				next, rest = rest[0], rest[8:]
				continue
			}
			break
		}
		if isIPv6ExtensionHeader(next) {
			return
		}
		p.proto = next
		l4 = rest
	default:
		return
	}
	switch p.proto {
	case protoTCP:
		if len(l4) < 14 {
			return
		}
		p.sport, p.dport, p.hasPorts = binary.BigEndian.Uint16(l4[0:2]), binary.BigEndian.Uint16(l4[2:4]), true
		p.tcpFlags = l4[13]
	case protoUDP:
		if len(l4) < 4 {
			return
		}
		p.sport, p.dport, p.hasPorts = binary.BigEndian.Uint16(l4[0:2]), binary.BigEndian.Uint16(l4[2:4]), true
	case protoICMP, protoICMPv6:
		if len(l4) < 8 {
			return
		}
		p.icmpType = l4[0]
		// Echo identifier stands in for both ports.
		p.sport = binary.BigEndian.Uint16(l4[4:6])
		p.dport = p.sport
	}
	p.ok = true
	return
}

// isIPv6ExtensionHeader: IANA's IPv6 extension header numbers.
func isIPv6ExtensionHeader(n uint8) bool {
	switch n {
	case 0, 43, 44, 50, 51, 60, 135, 139, 140, 253, 254:
		return true
	}
	return false
}

func isEchoRequest(p *packet) bool {
	return (p.proto == protoICMP && p.icmpType == 8) || (p.proto == protoICMPv6 && p.icmpType == 128)
}

func isEchoReply(p *packet) bool {
	return (p.proto == protoICMP && p.icmpType == 0) || (p.proto == protoICMPv6 && p.icmpType == 129)
}

func isICMPError(p *packet) bool {
	if p.proto == protoICMP {
		return p.icmpType == 3 || p.icmpType == 11 || p.icmpType == 12
	}
	return p.proto == protoICMPv6 && p.icmpType >= 1 && p.icmpType <= 4
}

func timeout(proto uint8) time.Duration {
	switch proto {
	case protoTCP:
		return TCPTimeout
	case protoUDP:
		return UDPTimeout
	}
	return ICMPTimeout
}

// Outbound records a packet the node sends.
func (f *Filter) Outbound(b []byte) {
	p := parse(b)
	if !p.ok || p.fragment {
		return
	}
	switch {
	case p.proto == protoTCP, p.proto == protoUDP, isEchoRequest(&p):
	default:
		return
	}
	k := flowKey{proto: p.proto, local: netip.AddrPortFrom(p.src, p.sport), remote: netip.AddrPortFrom(p.dst, p.dport)}
	if p.proto == protoICMP || p.proto == protoICMPv6 {
		k.remote = netip.AddrPortFrom(p.dst, 0)
	}
	f.trackOut(k)
}

func (f *Filter) trackOut(k flowKey) {
	now := f.now()
	f.mu.Lock()
	defer f.mu.Unlock()
	f.pruneLocked(now, false)
	if _, ok := f.flows[k]; !ok && len(f.flows) >= MaxFlows {
		f.pruneLocked(now, true)
		if len(f.flows) >= MaxFlows {
			return
		}
	}
	f.flows[k] = now.Add(timeout(k.proto))
}

// trackIn records a flow a peer started; false if the peer (or all peers)
// already hold their share of the table.
func (f *Filter) trackIn(k flowKey) bool {
	now := f.now()
	src := k.remote.Addr()
	f.mu.Lock()
	defer f.mu.Unlock()
	f.pruneLocked(now, false)
	if _, ok := f.inFlows[k]; !ok {
		if f.perSrc[src] >= MaxInboundPerSource || len(f.inFlows) >= MaxInboundFlows {
			f.pruneLocked(now, true)
			if f.perSrc[src] >= MaxInboundPerSource || len(f.inFlows) >= MaxInboundFlows {
				return false
			}
		}
		f.perSrc[src]++
	}
	f.inFlows[k] = now.Add(timeout(k.proto))
	return true
}

// pruneLocked drops expired flows every 10 s; a forced prune (table full)
// runs at most once a second.
func (f *Filter) pruneLocked(now time.Time, force bool) {
	if force {
		if now.Sub(f.lastForce) < time.Second {
			return
		}
		f.lastForce = now
	} else if now.Sub(f.lastPrune) < 10*time.Second {
		return
	}
	f.lastPrune = now
	for k, exp := range f.flows {
		if now.After(exp) {
			delete(f.flows, k)
		}
	}
	for k, exp := range f.inFlows {
		if now.After(exp) {
			delete(f.inFlows, k)
			if src := k.remote.Addr(); f.perSrc[src] <= 1 {
				delete(f.perSrc, src)
			} else {
				f.perSrc[src]--
			}
		}
	}
}

// knownFlow reports whether an inbound packet belongs to a tracked flow,
// and refreshes it.
func (f *Filter) knownFlow(k flowKey) bool {
	now := f.now()
	f.mu.Lock()
	defer f.mu.Unlock()
	if exp, ok := f.flows[k]; ok && !now.After(exp) {
		f.flows[k] = now.Add(timeout(k.proto))
		return true
	}
	if exp, ok := f.inFlows[k]; ok && !now.After(exp) {
		f.inFlows[k] = now.Add(timeout(k.proto))
		return true
	}
	return false
}

// Inbound reports whether a packet from a peer may be delivered.
func (f *Filter) Inbound(b []byte) bool {
	p := parse(b)
	if !p.ok {
		f.Dropped.Add(1)
		return false
	}
	if local := f.local.Load(); local != nil && !containsAddr(*local, p.dst) {
		f.Dropped.Add(1)
		return false
	}
	if p.fragment || isICMPError(&p) {
		return true
	}
	k := flowKey{proto: p.proto, local: netip.AddrPortFrom(p.dst, p.dport), remote: netip.AddrPortFrom(p.src, p.sport)}
	if p.proto == protoICMP || p.proto == protoICMPv6 {
		k.remote = netip.AddrPortFrom(p.src, 0)
	}
	switch {
	case p.proto == protoTCP:
		if f.knownFlow(k) {
			return true
		}
		// Only a SYN may start a connection.
		if p.tcpFlags&0x12 != 0x02 || !f.ruleAccepts(&p) || !f.trackIn(k) {
			f.Dropped.Add(1)
			return false
		}
	case p.proto == protoUDP:
		if f.knownFlow(k) {
			return true
		}
		if !f.ruleAccepts(&p) || !f.trackIn(k) {
			f.Dropped.Add(1)
			return false
		}
	case isEchoReply(&p):
		if !f.knownFlow(k) {
			f.Dropped.Add(1)
			return false
		}
		return true
	default:
		// Echo requests and other protocols.
		if !f.ruleAccepts(&p) {
			f.Dropped.Add(1)
			return false
		}
	}
	f.Accepted.Add(1)
	return true
}

func (f *Filter) ruleAccepts(p *packet) bool {
	proto := p.proto
	if proto == protoICMPv6 {
		proto = protoICMP
	}
	for _, r := range *f.rules.Load() {
		if r.proto != 0 && r.proto != proto {
			continue
		}
		if !containsAddr(r.src, p.src) {
			continue
		}
		if len(r.ports) > 0 {
			if !p.hasPorts || !inPorts(r.ports, p.dport) {
				continue
			}
		}
		return r.accept
	}
	return false
}

func containsAddr(ps []netip.Prefix, a netip.Addr) bool {
	for _, p := range ps {
		if p.Contains(a) {
			return true
		}
	}
	return false
}

func inPorts(rs []PortRange, port uint16) bool {
	for _, r := range rs {
		if port >= r.First && port <= r.Last {
			return true
		}
	}
	return false
}
