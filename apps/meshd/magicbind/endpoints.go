package magicbind

import (
	"net"
	"net/netip"
	"slices"
	"strings"
	"time"

	"uzek.local/derp/stun"
	"uzek.local/meshd/disco"
)

// excludedInterface reports whether the interface name matches any exclusion pattern.
// Patterns are case-insensitive; * is a wildcard.
func excludedInterface(name string, patterns []string) bool {
	lower := strings.ToLower(name)
	for _, pat := range patterns {
		if matchPattern(lower, strings.ToLower(pat)) {
			return true
		}
	}
	return false
}

// matchPattern matches a string against a pattern with * wildcard (case-insensitive already).
func matchPattern(s, pat string) bool {
	if pat == "*" {
		return true
	}
	parts := strings.Split(pat, "*")
	if len(parts) == 1 {
		return s == pat
	}
	// Check prefix
	if !strings.HasPrefix(s, parts[0]) {
		return false
	}
	// Check suffix
	if !strings.HasSuffix(s, parts[len(parts)-1]) {
		return false
	}
	// Check middle parts in order
	idx := len(parts[0])
	for i := 1; i < len(parts)-1; i++ {
		nextIdx := strings.Index(s[idx:], parts[i])
		if nextIdx == -1 {
			return false
		}
		idx += nextIdx + len(parts[i])
	}
	return true
}

// maybeRefreshEndpoints re-runs STUN and re-reads interface addresses
// periodically, and as soon as it sees the interfaces change (it looks
// every interfaceInterval, and at once after the sockets were opened).
func (b *Bind) maybeRefreshEndpoints(now time.Time) {
	b.mu.Lock()
	look := b.closeCh != nil && (b.lastSTUN.IsZero() || now.Sub(b.lastIfaces) >= interfaceInterval)
	if look {
		b.lastIfaces = now
	}
	b.mu.Unlock()
	if !look {
		return
	}
	ifaces, err := listInterfaces()
	if err != nil {
		return
	}
	sig := interfaceSignature(ifaces, b.excludeIfaces)
	b.mu.Lock()
	open := b.closeCh != nil
	changed := sig != b.ifaceSig
	due := now.Sub(b.lastSTUN) >= STUNInterval
	b.mu.Unlock()
	if !open || (!changed && !due) {
		return
	}
	if changed && !due {
		b.logf("magicbind: network interfaces changed, refreshing paths")
	}
	b.mu.Lock()
	b.ifaceSig = sig
	b.lastSTUN = now
	b.ifaceAddrs = interfaceAddrs(ifaces, b.opts.IncludeLoopback, b.excludeIfaces)
	b.mu.Unlock()

	b.sendSTUN()
	b.updateLocalEndpoints()
	if changed {
		b.derpNetworkChange(ifaces)
		b.onNetworkChange()
	}
}

// derpNetworkChange tells the relay connections about the machine's current
// addresses.
func (b *Bind) derpNetworkChange(ifaces []localInterface) {
	var addrs []netip.Addr
	for _, ifc := range ifaces {
		addrs = append(addrs, ifc.addrs...)
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	for _, d := range b.derps {
		d.networkChanged(addrs)
	}
}

// onNetworkChange re-verifies every active peer's paths at once. A direct
// path is kept: it still has to answer within TrustWindow, so a path that
// the change really broke falls back to DERP within that time, while one
// that still works (most changes are an unrelated adapter, a temporary IPv6
// address or a Teredo address coming and going) is not interrupted. The
// field test saw paths reset and traffic hop over DERP ten times in half an
// hour on a PC whose network never changed.
func (b *Bind) onNetworkChange() {
	b.mu.Lock()
	var active []PeerConfig
	now := time.Now()
	for k, p := range b.peers {
		if p.active(now) {
			p.lastDiscovery = now
			p.lastHeartbeat = now
			active = append(active, PeerConfig{NodeKey: k})
		}
	}
	b.mu.Unlock()
	for _, p := range active {
		// discover pings every candidate, the current path included, and
		// sends our new candidates through DERP.
		b.discover(p.NodeKey)
	}
}

// sendSTUN asks every STUN server for our public address. Names are looked
// up in the background: right after a network change a lookup can take
// seconds, and this runs on the goroutine that keeps the paths alive. Until
// then the address found last time is used.
func (b *Bind) sendSTUN() {
	for _, srv := range b.opts.STUNServers {
		b.mu.Lock()
		known := b.stunAddrs[srv]
		b.mu.Unlock()
		if known.IsValid() {
			b.sendSTUNTo(srv, known)
		}
		if known.IsValid() && known.String() == srv {
			continue // an address, not a name
		}
		go func() {
			ua, err := net.ResolveUDPAddr("udp", srv)
			if err != nil {
				return
			}
			ap := ua.AddrPort()
			ap = netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port())
			b.mu.Lock()
			changed := b.stunAddrs[srv] != ap
			b.stunAddrs[srv] = ap
			b.mu.Unlock()
			if changed {
				b.sendSTUNTo(srv, ap)
			}
		}()
	}
}

func (b *Bind) sendSTUNTo(srv string, ap netip.AddrPort) {
	tx := stun.NewTxID()
	b.mu.Lock()
	if len(b.stunTx) > 64 {
		clear(b.stunTx)
	}
	b.stunTx[tx] = srv
	b.mu.Unlock()
	b.sendUDP(ap, stun.Request(tx))
}

func (b *Bind) handleSTUN(pkt []byte) {
	tx, addr, err := stun.ParseResponse(pkt)
	if err != nil {
		return
	}
	b.mu.Lock()
	srv, ok := b.stunTx[tx]
	if ok {
		delete(b.stunTx, tx)
	}
	old := b.reflexive[srv]
	if ok {
		b.reflexive[srv] = addr
	}
	b.mu.Unlock()
	if !ok {
		return
	}
	if old != addr {
		b.logf("magicbind: STUN %s sees us at %s", srv, addr)
		b.updateLocalEndpoints()
		b.announceEndpoints()
	}
}

// announceEndpoints sends our new candidates to active peers.
func (b *Bind) announceEndpoints() {
	b.mu.Lock()
	eps := append([]netip.AddrPort(nil), b.localEPs...)
	var active []PeerConfig
	now := time.Now()
	for k, p := range b.peers {
		if p.active(now) {
			active = append(active, PeerConfig{NodeKey: k})
		}
	}
	b.mu.Unlock()
	for _, p := range active {
		b.sendDiscoDERP(p.NodeKey, &disco.CallMeMaybe{Endpoints: eps})
	}
}

// updateLocalEndpoints recomputes our candidate addresses: interface
// addresses and STUN results. (Addresses in Pongs are not used: a relaying
// attacker could otherwise get its own address advertised to every peer.)
func (b *Bind) updateLocalEndpoints() {
	b.mu.Lock()
	defer b.mu.Unlock()
	port := b.port
	var eps []netip.AddrPort
	add := func(ap netip.AddrPort) {
		if !ap.IsValid() || ap.Port() == 0 || b.excluded(ap.Addr()) || slices.Contains(eps, ap) {
			return
		}
		eps = append(eps, ap)
	}
	for _, a := range b.reflexive {
		add(a)
	}
	for _, a := range b.ifaceAddrs {
		add(netip.AddrPortFrom(a, port))
	}
	if len(eps) > disco.MaxCallMeMaybeEndpoints {
		eps = eps[:disco.MaxCallMeMaybeEndpoints]
	}
	b.localEPs = eps
}

// usableRemote reports whether a peer's advertised address may become a
// direct path candidate.
func (b *Bind) usableRemote(ap netip.AddrPort) bool {
	if !ap.IsValid() || ap.Port() == 0 {
		return false
	}
	a := ap.Addr()
	return (a.IsGlobalUnicast() || a.IsLoopback()) && !b.excluded(a)
}

func (b *Bind) excluded(a netip.Addr) bool {
	for _, p := range b.opts.ExcludePrefixes {
		if p.Contains(a) {
			return true
		}
	}
	return false
}

// LocalEndpoints returns the node's current candidate addresses (what the
// control plane should tell peers).
func (b *Bind) LocalEndpoints() []netip.AddrPort {
	b.mu.Lock()
	defer b.mu.Unlock()
	return append([]netip.AddrPort(nil), b.localEPs...)
}

// interfaceAddrs returns the addresses of ifaces that peers might reach.
func interfaceAddrs(ifaces []localInterface, includeLoopback bool, excludePatterns []string) []netip.Addr {
	var out []netip.Addr
	for _, ifc := range ifaces {
		if ifc.loopback && !includeLoopback {
			continue
		}
		// Exclude virtual/synthetic interfaces by name
		if excludedInterface(ifc.name, excludePatterns) {
			continue
		}
		for _, ip := range ifc.addrs {
			if ip.IsLinkLocalUnicast() || ip.IsMulticast() || ip.IsUnspecified() {
				continue
			}
			if ip.IsLoopback() && !includeLoopback {
				continue
			}
			out = append(out, ip)
		}
	}
	return out
}

// interfaceSignature changes when interfaces or their addresses change.
func interfaceSignature(ifaces []localInterface, excludePatterns []string) string {
	addrs := interfaceAddrs(ifaces, true, excludePatterns)
	s := make([]string, len(addrs))
	for i, a := range addrs {
		s[i] = a.String()
	}
	slices.Sort(s)
	return strings.Join(s, ",")
}
