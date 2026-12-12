package mesh

import (
	"errors"
	"fmt"
	"net/netip"
)

// Default mesh ranges: the carrier-grade NAT block and a ULA prefix. A
// node's IPv6 address embeds its IPv4 address, so only IPv4 is allocated.
var (
	DefaultIPv4Prefix = netip.MustParsePrefix("100.64.0.0/10")
	DefaultIPv6Prefix = netip.MustParsePrefix("fd7a:7a6b:6d73::/48")
)

// serviceBlock is kept free inside the default range for future mesh
// services (for example a DNS resolver).
var serviceBlock = netip.MustParsePrefix("100.100.100.0/24")

// ErrPoolExhausted means no free address is left.
var ErrPoolExhausted = errors.New("mesh: address pool exhausted")

// allocator hands out IPv4 addresses from a prefix. It is not safe for
// concurrent use; Store serializes calls.
type allocator struct {
	v4     netip.Prefix
	v6     netip.Prefix
	used   map[netip.Addr]string // address -> node ID
	cursor netip.Addr
}

func newAllocator(v4, v6 netip.Prefix) (*allocator, error) {
	if !v4.Addr().Is4() || v4.Bits() > 30 {
		return nil, fmt.Errorf("mesh: ipv4 prefix %s must be an IPv4 prefix of /30 or larger", v4)
	}
	if !v6.Addr().Is6() || v6.Bits() > 96 {
		return nil, fmt.Errorf("mesh: ipv6 prefix %s must be an IPv6 prefix of /96 or larger", v6)
	}
	v4, v6 = v4.Masked(), v6.Masked()
	return &allocator{v4: v4, v6: v6, used: make(map[netip.Addr]string), cursor: v4.Addr()}, nil
}

// usable reports whether a may be given to a node: inside the prefix, not
// the first or last address of the prefix, not ending in .0 or .255 and
// not in the reserved service block.
func (a *allocator) usable(ip netip.Addr) bool {
	if !ip.Is4() || !a.v4.Contains(ip) {
		return false
	}
	b := ip.As4()
	if b[3] == 0 || b[3] == 255 {
		return false
	}
	if ip == a.v4.Addr() || ip == lastAddr(a.v4) {
		return false
	}
	if a.v4.Bits() <= serviceBlock.Bits() && a.v4.Overlaps(serviceBlock) && serviceBlock.Contains(ip) {
		return false
	}
	return true
}

// assign returns an address for nodeID: the first requested address that is
// usable and free (or already held by nodeID), otherwise the next free one.
func (a *allocator) assign(nodeID string, requested []netip.Addr) (netip.Addr, error) {
	for _, ip := range requested {
		if !a.usable(ip) {
			continue
		}
		if owner, ok := a.used[ip]; ok && owner != nodeID {
			continue
		}
		a.used[ip] = nodeID
		return ip, nil
	}
	ip := a.cursor
	for range a.size() {
		ip = ip.Next()
		if !a.v4.Contains(ip) {
			ip = a.v4.Addr()
		}
		if !a.usable(ip) {
			continue
		}
		if _, taken := a.used[ip]; taken {
			continue
		}
		a.used[ip] = nodeID
		a.cursor = ip
		return ip, nil
	}
	return netip.Addr{}, ErrPoolExhausted
}

// release frees ip if nodeID holds it.
func (a *allocator) release(nodeID string, ip netip.Addr) {
	if owner, ok := a.used[ip]; ok && owner == nodeID {
		delete(a.used, ip)
	}
}

func (a *allocator) size() int {
	return 1 << min(32-a.v4.Bits(), 30)
}

// ipv6For embeds v4 in the last 32 bits of the IPv6 prefix.
func (a *allocator) ipv6For(v4 netip.Addr) netip.Addr {
	b := a.v6.Addr().As16()
	v := v4.As4()
	copy(b[12:], v[:])
	return netip.AddrFrom16(b)
}

func lastAddr(p netip.Prefix) netip.Addr {
	b := p.Masked().Addr().As4()
	host := uint32(1)<<(32-p.Bits()) - 1
	n := uint32(b[0])<<24 | uint32(b[1])<<16 | uint32(b[2])<<8 | uint32(b[3])
	n |= host
	return netip.AddrFrom4([4]byte{byte(n >> 24), byte(n >> 16), byte(n >> 8), byte(n)})
}
