package magicbind

import (
	"encoding/binary"
	"net/netip"
	"sync/atomic"
	"time"

	"uzek.local/derp/key"
	"uzek.local/meshd/disco"
)

const (
	// maxCandidates bounds the addresses tracked per peer.
	maxCandidates = 64
	// maxSeenPings bounds the replay cache per peer.
	maxSeenPings = 4096
	// pingRate/pingBurst limit Pings answered per peer (token bucket).
	pingRate  = 20.0
	pingBurst = 40.0
	// cmmRate/cmmBurst limit CallMeMaybes handled per peer. After a network
	// change a peer sends two or three in a row (its new interface address
	// at once, its new public address when STUN answers): all of them count.
	cmmRate  = 1.0
	cmmBurst = 4.0
	// maxUnansweredDirectInits is how many WireGuard handshake initiations
	// may go over a direct path without any WireGuard data coming back from
	// the peer before the path is distrusted (see DirectBanDuration).
	maxUnansweredDirectInits = 1
)

var (
	// PingMaxAge is how far a Ping's send time may be from our clock. Older
	// (replayed) Pings are dropped.
	PingMaxAge = 60 * time.Second
	// DirectBanDuration is how long a direct path that passes Pings but not
	// WireGuard traffic stays unused (a broken middlebox, or someone
	// relaying discovery but dropping data).
	DirectBanDuration = 30 * time.Second
)

// WireGuard message types (first byte of every WireGuard packet).
const (
	wgInitiation = 1
	wgResponse   = 2
	wgTransport  = 4
)

// wgIndex returns the session index at bytes 4-8: the sender's index in
// initiations and responses, the receiver's index in transport packets.
func wgIndex(pkt []byte) uint32 { return binary.LittleEndian.Uint32(pkt[4:8]) }

func wgType(pkt []byte) byte {
	if len(pkt) < 8 || pkt[1] != 0 || pkt[2] != 0 || pkt[3] != 0 {
		return 0
	}
	return pkt[0]
}

// peer is the path state of one peer. Guarded by Bind.mu except wgRecv.
type peer struct {
	nodeKey  key.Public
	discoKey key.Public
	shared   key.Shared // box key with discoKey; valid when hasDisco
	hasDisco bool
	derp     string
	ep       *Endpoint
	derpEP   *derpEndpoint

	cfgEndpoints map[netip.AddrPort]bool
	candidates   map[netip.AddrPort]*candidate
	pending      map[disco.TxID]pendingPing
	seenPings    map[disco.TxID]time.Time

	best          netip.AddrPort
	lastSend      time.Time
	lastDiscovery time.Time
	lastHeartbeat time.Time
	pings         tokenBucket
	callMeMaybes  tokenBucket

	// Handshake watchdog: recent handshake messages sent over the direct
	// path, and until when the direct path is banned.
	directSessions []*wgSession
	directBanUntil time.Time
}

// wgSession is a WireGuard session index we announced in a handshake
// message. It is confirmed when a transport packet for it arrives, which
// proves that the peer completed the handshake and its traffic reaches us.
type wgSession struct {
	p         *peer
	at        time.Time
	confirmed atomic.Bool
}

type candidate struct {
	lastPing time.Time
	lastPong time.Time
	latency  time.Duration
	learned  time.Time // when it was learned from the peer (zero: from config)
}

type pendingPing struct {
	to   netip.AddrPort
	sent time.Time
}

func newPeer(k key.Public, ep *Endpoint) *peer {
	return &peer{
		nodeKey:      k,
		ep:           ep,
		derpEP:       &derpEndpoint{key: k},
		cfgEndpoints: make(map[netip.AddrPort]bool),
		candidates:   make(map[netip.AddrPort]*candidate),
		pending:      make(map[disco.TxID]pendingPing),
		seenPings:    make(map[disco.TxID]time.Time),
		pings:        tokenBucket{rate: pingRate, burst: pingBurst, tokens: pingBurst},
		callMeMaybes: tokenBucket{rate: cmmRate, burst: cmmBurst, tokens: cmmBurst},
	}
}

func (p *peer) derpURL(home string) string {
	if p.derp != "" {
		return p.derp
	}
	return home
}

func (p *peer) resetPaths() {
	p.best = netip.AddrPort{}
	for _, c := range p.candidates {
		c.lastPong = time.Time{}
	}
	p.pending = make(map[disco.TxID]pendingPing)
}

func (p *peer) setConfigEndpoints(eps []netip.AddrPort) {
	p.cfgEndpoints = make(map[netip.AddrPort]bool, len(eps))
	for _, ep := range eps {
		if ep.IsValid() {
			p.cfgEndpoints[ep] = true
			p.addCandidate(ep, time.Time{})
		}
	}
}

// addCandidate records ap as a possible path. learned is when the peer told
// us about it (CallMeMaybe or an incoming Ping); learned candidates expire.
func (p *peer) addCandidate(ap netip.AddrPort, learned time.Time) *candidate {
	c := p.candidates[ap]
	if c == nil {
		if len(p.candidates) >= maxCandidates {
			p.evictCandidate()
		}
		c = &candidate{}
		p.candidates[ap] = c
	}
	if !learned.IsZero() {
		c.learned = learned
	}
	return c
}

func (p *peer) evictCandidate() {
	var victim netip.AddrPort
	var oldest time.Time
	for ap, c := range p.candidates {
		if p.cfgEndpoints[ap] || ap == p.best {
			continue
		}
		t := c.lastPong
		if t.IsZero() {
			t = c.learned
		}
		if !victim.IsValid() || t.Before(oldest) {
			victim, oldest = ap, t
		}
	}
	if victim.IsValid() {
		delete(p.candidates, victim)
	}
}

// directAddr returns the direct path to use now, if one is trusted.
func (p *peer) directAddr(now time.Time) (netip.AddrPort, bool) {
	if !p.best.IsValid() || now.Before(p.directBanUntil) {
		return netip.AddrPort{}, false
	}
	c := p.candidates[p.best]
	if c == nil || now.Sub(c.lastPong) > TrustWindow {
		return netip.AddrPort{}, false
	}
	return p.best, true
}

// lastWorking returns the direct path that answered most recently, however
// long ago and even during a ban: the one to try when the relay is down too.
// An idle peer stops checking its paths, so without this its answer to a
// handshake that did arrive directly would be lost in the dead relay.
func (p *peer) lastWorking() netip.AddrPort {
	var last netip.AddrPort
	var at time.Time
	for ap, c := range p.candidates {
		if c.lastPong.After(at) {
			last, at = ap, c.lastPong
		}
	}
	return last
}

// chooseBest picks the trusted candidate with the lowest latency, keeping
// the current one unless another is clearly faster.
func (p *peer) chooseBest(now time.Time) {
	if now.Before(p.directBanUntil) {
		p.best = netip.AddrPort{}
		return
	}
	var best netip.AddrPort
	var bestLat time.Duration
	for ap, c := range p.candidates {
		if now.Sub(c.lastPong) > TrustWindow {
			continue
		}
		if !best.IsValid() || c.latency < bestLat {
			best, bestLat = ap, c.latency
		}
	}
	if cur, ok := p.directAddr(now); ok && best != cur {
		curLat := p.candidates[cur].latency
		if bestLat*5 >= curLat*4 { // less than 20% better: stay
			return
		}
	}
	p.best = best
}

func (p *peer) active(now time.Time) bool {
	return !p.lastSend.IsZero() && now.Sub(p.lastSend) < ActiveTimeout
}

// tokenBucket limits how often something is done for a peer.
type tokenBucket struct {
	rate, burst float64 // per second; at most
	tokens      float64
	last        time.Time
}

func (t *tokenBucket) allow(now time.Time) bool {
	t.tokens = min(t.burst, t.tokens+now.Sub(t.last).Seconds()*t.rate)
	t.last = now
	if t.tokens < 1 {
		return false
	}
	t.tokens--
	return true
}

// checkWatchdog is called (with Bind.mu held) for every WireGuard handshake
// message (initiation or response) about to be sent over the direct path.
// When the previous maxUnansweredDirectInits such messages within a minute
// all went unanswered (no transport packet for their session arrived, by
// any path), the direct path loses WireGuard traffic although it passes
// discovery: it is banned for DirectBanDuration and false is returned.
func (p *peer) checkWatchdog(now time.Time, s *wgSession) bool {
	unanswered := 0
	for _, prev := range p.directSessions {
		if !prev.confirmed.Load() && now.Sub(prev.at) < time.Minute {
			unanswered++
		}
	}
	if unanswered >= maxUnansweredDirectInits {
		p.directSessions = nil
		p.directBanUntil = now.Add(DirectBanDuration)
		p.best = netip.AddrPort{}
		return false
	}
	p.directSessions = append(p.directSessions, s)
	if len(p.directSessions) > maxUnansweredDirectInits {
		p.directSessions = p.directSessions[len(p.directSessions)-maxUnansweredDirectInits:]
	}
	return true
}

// heartbeat keeps direct paths of active peers verified and probes peers
// that have none.
func (b *Bind) heartbeat(now time.Time) {
	type ping struct {
		k  key.Public
		to netip.AddrPort
	}
	var pings []ping
	var discover []key.Public

	b.mu.Lock()
	for k, p := range b.peers {
		for tx, pp := range p.pending {
			if now.Sub(pp.sent) > 5*time.Second {
				delete(p.pending, tx)
			}
		}
		for tx, t := range p.seenPings {
			if now.Sub(t) > 2*PingMaxAge {
				delete(p.seenPings, tx)
			}
		}
		for ap, c := range p.candidates {
			if !c.learned.IsZero() && !p.cfgEndpoints[ap] && now.Sub(c.learned) > 2*time.Minute && now.Sub(c.lastPong) > 2*time.Minute {
				delete(p.candidates, ap)
			}
		}
		if !p.active(now) || !p.hasDisco || now.Before(p.directBanUntil) {
			continue
		}
		if addr, ok := p.directAddr(now); ok {
			if now.Sub(p.lastHeartbeat) >= HeartbeatInterval {
				p.lastHeartbeat = now
				pings = append(pings, ping{k, addr})
			}
			continue
		}
		if p.best.IsValid() {
			// The direct path stopped answering: traffic is on DERP now.
			b.logf("magicbind: direct path to %s at %s lost, using DERP", k.ShortString(), p.best)
			p.best = netip.AddrPort{}
		}
		if now.Sub(p.lastDiscovery) >= DiscoveryInterval {
			p.lastDiscovery = now
			discover = append(discover, k)
		}
	}
	b.mu.Unlock()

	for _, pg := range pings {
		b.sendPing(pg.k, pg.to)
	}
	for _, k := range discover {
		b.discover(k)
	}
}

// discover pings every candidate of peer k and sends it our candidates
// through DERP so that it pings back.
func (b *Bind) discover(k key.Public) {
	b.mu.Lock()
	p := b.peers[k]
	if p == nil || !p.hasDisco {
		b.mu.Unlock()
		return
	}
	targets := make([]netip.AddrPort, 0, len(p.candidates))
	for ap := range p.candidates {
		targets = append(targets, ap)
	}
	eps := append([]netip.AddrPort(nil), b.localEPs...)
	b.mu.Unlock()

	for _, ap := range targets {
		b.sendPing(k, ap)
	}
	if len(eps) > 0 {
		b.sendDiscoDERP(k, &disco.CallMeMaybe{Endpoints: eps})
	}
}

func (b *Bind) sendPing(k key.Public, to netip.AddrPort) {
	now := time.Now()
	b.mu.Lock()
	p := b.peers[k]
	if p == nil || !p.hasDisco {
		b.mu.Unlock()
		return
	}
	tx := disco.NewTxID()
	p.pending[tx] = pendingPing{to: to, sent: now}
	if c := p.candidates[to]; c != nil {
		c.lastPing = now
	}
	pkt := disco.Seal(&p.shared, b.discoPub, &disco.Ping{TxID: tx, NodeKey: b.nodePub, Sent: now})
	b.mu.Unlock()
	b.sendUDP(to, pkt)
}

func (b *Bind) sendDiscoDERP(k key.Public, m disco.Message) {
	b.mu.Lock()
	p := b.peers[k]
	if p == nil || !p.hasDisco {
		b.mu.Unlock()
		return
	}
	pkt := disco.Seal(&p.shared, b.discoPub, m)
	dc := b.derpConnLocked(p.derpURL(b.opts.HomeDERP))
	b.mu.Unlock()
	if dc != nil {
		dc.send(k, pkt)
	}
}

// discoSource says where a disco packet came from.
type discoSource struct {
	udp      netip.AddrPort // direct UDP source, when not through DERP
	viaDERP  bool
	derpNode key.Public // DERP: the sending node's key
}

func (b *Bind) handleDisco(pkt []byte, src discoSource) {
	sender, ok := disco.SenderKey(pkt)
	if !ok {
		return
	}
	b.mu.Lock()
	p := b.byDisco[sender]
	var shared key.Shared
	if p != nil {
		shared = p.shared
	}
	b.mu.Unlock()
	if p == nil || !p.hasDisco {
		return // not a configured peer
	}
	if src.viaDERP && src.derpNode != p.nodeKey {
		return // the disco key belongs to another node
	}
	msg, err := disco.Open(&shared, pkt)
	if err != nil {
		return
	}
	now := time.Now()

	switch m := msg.(type) {
	case *disco.Ping:
		if m.NodeKey != p.nodeKey {
			return
		}
		if age := now.Sub(m.Sent); age > PingMaxAge || age < -PingMaxAge {
			return // replayed, or the clocks are far apart
		}
		b.mu.Lock()
		if _, dup := p.seenPings[m.TxID]; dup || len(p.seenPings) >= maxSeenPings || !p.pings.allow(now) {
			b.mu.Unlock()
			return
		}
		p.seenPings[m.TxID] = now
		b.mu.Unlock()

		pong := disco.Seal(&shared, b.discoPub, &disco.Pong{TxID: m.TxID, Src: src.udp})
		if src.viaDERP {
			b.sendDERPTo(p.nodeKey, pong)
			return
		}
		b.sendUDP(src.udp, pong)
		// The peer reached us from src.udp: try that address ourselves.
		b.mu.Lock()
		c := p.addCandidate(src.udp, now)
		_, trusted := p.directAddr(now)
		pingBack := !trusted && now.Sub(c.lastPing) > 250*time.Millisecond
		b.mu.Unlock()
		if pingBack {
			b.sendPing(p.nodeKey, src.udp)
		}

	case *disco.Pong:
		if src.viaDERP {
			return // we only ping direct paths
		}
		b.mu.Lock()
		pp, ok := p.pending[m.TxID]
		if !ok || pp.to != src.udp {
			b.mu.Unlock()
			return // not ours, or not from the address we pinged
		}
		delete(p.pending, m.TxID)
		c := p.addCandidate(pp.to, time.Time{})
		c.lastPong = now
		c.latency = now.Sub(pp.sent)
		_, hadDirect := p.directAddr(now)
		p.chooseBest(now)
		newBest, haveDirect := p.directAddr(now)
		b.mu.Unlock()
		if !hadDirect && haveDirect {
			b.logf("magicbind: direct path to %s at %s (%v)", p.nodeKey.ShortString(), newBest, c.latency.Round(time.Microsecond))
		}

	case *disco.CallMeMaybe:
		if !src.viaDERP {
			return // only accepted through the relay, which authenticates the node
		}
		b.mu.Lock()
		if !p.callMeMaybes.allow(now) {
			b.mu.Unlock()
			return
		}
		var targets []netip.AddrPort
		for _, ap := range m.Endpoints {
			if !b.usableRemote(ap) {
				continue
			}
			c := p.addCandidate(ap, now)
			if now.Sub(c.lastPing) > 250*time.Millisecond {
				targets = append(targets, ap)
			}
		}
		b.mu.Unlock()
		for _, ap := range targets {
			b.sendPing(p.nodeKey, ap)
		}
	}
}
