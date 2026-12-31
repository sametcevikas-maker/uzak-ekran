// Package ostun opens a system TUN device for meshd (Wintun on Windows,
// /dev/net/tun on Linux, utun on macOS) and keeps its addresses and routes
// in step with the mesh.
//
// Only the peers' own prefixes are routed to the device, never the whole
// mesh range: 100.64.0.0/10 is also used by carrier-grade NAT and by other
// mesh VPNs (Tailscale) that may run on the same machine.
package ostun

import (
	"cmp"
	"net/netip"
	"slices"

	"golang.zx2c4.com/wireguard/tun"
)

// Options configures Open.
type Options struct {
	// Name is the interface name ("UzakMesh" on Windows, "uzakmesh0" on
	// Linux). macOS always picks the next free utunN.
	Name string
	MTU  int
	// Firewall lets every inbound connection on the device through the
	// Windows firewall (meshd's own packet filter applies the mesh ACL).
	// Without it only ping, meshd's own UDP and FirewallApp are let in; other
	// services follow the firewall's public-network rules. Ignored elsewhere.
	Firewall bool
	// FirewallApp is the full path of a program whose UDP the Windows firewall
	// lets in on the device (empty: none).
	FirewallApp string
	Logf        func(format string, args ...any)
}

// Router puts addresses and routes on the device. It implements
// engine.Router.
type Router interface {
	// Set gives the device addrs and routes the prefixes in routes to it.
	Set(addrs, routes []netip.Prefix) error
	Close() error
}

// Open creates the TUN device and its router. It needs administrator (root)
// rights.
func Open(opts Options) (tun.Device, Router, error) {
	if opts.Logf == nil {
		opts.Logf = func(string, ...any) {}
	}
	return open(opts)
}

// diff returns what to add to and remove from old to get to next.
func diff(old, next []netip.Prefix) (add, del []netip.Prefix) {
	for _, p := range next {
		if !slices.Contains(old, p) {
			add = append(add, p)
		}
	}
	for _, p := range old {
		if !slices.Contains(next, p) {
			del = append(del, p)
		}
	}
	return add, del
}

// only4 drops IPv6 prefixes (the system has IPv6 off).
func only4(ps []netip.Prefix) []netip.Prefix {
	out := make([]netip.Prefix, 0, len(ps))
	for _, p := range ps {
		if p.Addr().Is4() {
			out = append(out, p)
		}
	}
	return out
}

// without returns the prefixes of ps that are not in drop.
func without(ps, drop []netip.Prefix) []netip.Prefix {
	out := make([]netip.Prefix, 0, len(ps))
	for _, p := range ps {
		if !slices.Contains(drop, p) {
			out = append(out, p)
		}
	}
	return out
}

// normalize masks, sorts and dedups prefixes.
func normalize(ps []netip.Prefix) []netip.Prefix {
	out := make([]netip.Prefix, 0, len(ps))
	for _, p := range ps {
		if p.IsValid() {
			out = append(out, p.Masked())
		}
	}
	slices.SortFunc(out, func(a, b netip.Prefix) int {
		if c := a.Addr().Compare(b.Addr()); c != 0 {
			return c
		}
		return cmp.Compare(a.Bits(), b.Bits())
	})
	return slices.Compact(out)
}

// hostPrefixes turns interface addresses into host prefixes (/32, /128):
// the device gets no on-link route for the whole mesh range.
func hostPrefixes(addrs []netip.Prefix) []netip.Prefix {
	out := make([]netip.Prefix, 0, len(addrs))
	for _, p := range addrs {
		if p.IsValid() {
			out = append(out, netip.PrefixFrom(p.Addr(), p.Addr().BitLen()))
		}
	}
	return normalize(out)
}
