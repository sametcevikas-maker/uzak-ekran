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

// seenAsTTL is how long an address a peer saw us at stays a candidate.
const seenAsTTL = 2 * time.Minute

// maybeRefreshEndpoints re-runs STUN and re-reads interface addresses
// periodically, and at once when the interfaces change.
func (b *Bind) maybeRefreshEndpoints(now time.Time) {
	sig := interfaceSignature()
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
	b.mu.Unlock()

	b.sendSTUN()
	b.updateLocalEndpoints()
	if changed {
		b.onNetworkChange()
	}
}

// onNetworkChange drops direct paths (they may be gone) so that traffic
// uses DERP until discovery finds paths on the new network.
func (b *Bind) onNetworkChange() {
	b.mu.Lock()
	var active []PeerConfig
	now := time.Now()
	for k, p := range b.peers {
		p.resetPaths()
		if p.active(now) {
			p.lastDiscovery = now
			active = append(active, PeerConfig{NodeKey: k})
		}
	}
	b.mu.Unlock()
	for _, p := range active {
		b.discover(p.NodeKey)
	}
}

func (b *Bind) sendSTUN() {
	for _, srv := range b.opts.STUNServers {
		ua, err := net.ResolveUDPAddr("udp", srv)
		if err != nil {
			continue
		}
		ap := ua.AddrPort()
		ap = netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port())
		tx := stun.NewTxID()
		b.mu.Lock()
		if len(b.stunTx) > 64 {
			clear(b.stunTx)
		}
		b.stunTx[tx] = srv
		b.mu.Unlock()
		b.sendUDP(ap, stun.Request(tx))
	}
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
// addresses, STUN results and addresses peers saw us at.
func (b *Bind) updateLocalEndpoints() {
	addrs := interfaceAddrs(b.opts.IncludeLoopback)
	now := time.Now()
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
	for a, t := range b.seenAs {
		if now.Sub(t) > seenAsTTL {
			delete(b.seenAs, a)
			continue
		}
		add(a)
	}
	for _, a := range addrs {
		add(netip.AddrPortFrom(a, port))
	}
	if len(eps) > disco.MaxCallMeMaybeEndpoints {
		eps = eps[:disco.MaxCallMeMaybeEndpoints]
	}
	b.localEPs = eps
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

func interfaceAddrs(includeLoopback bool) []netip.Addr {
	ifaces, err := net.Interfaces()
	if err != nil {
		return nil
	}
	var out []netip.Addr
	for _, ifc := range ifaces {
		if ifc.Flags&net.FlagUp == 0 {
			continue
		}
		if ifc.Flags&net.FlagLoopback != 0 && !includeLoopback {
			continue
		}
		addrs, err := ifc.Addrs()
		if err != nil {
			continue
		}
		for _, a := range addrs {
			ipn, ok := a.(*net.IPNet)
			if !ok {
				continue
			}
			ip, ok := netip.AddrFromSlice(ipn.IP)
			if !ok {
				continue
			}
			ip = ip.Unmap()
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
func interfaceSignature() string {
	addrs := interfaceAddrs(true)
	s := make([]string, len(addrs))
	for i, a := range addrs {
		s[i] = a.String()
	}
	slices.Sort(s)
	return strings.Join(s, ",")
}
