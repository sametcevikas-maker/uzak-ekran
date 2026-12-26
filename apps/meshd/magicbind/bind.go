// Package magicbind is a WireGuard conn.Bind that finds the best path to each
// peer by itself: a direct UDP path when NAT hole punching succeeds, and a
// DERP relay otherwise. WireGuard sees one stable endpoint per peer and its
// sessions survive path changes.
//
// How a path is found:
//   - The node learns its public ip:port with STUN, from the same UDP socket
//     that carries WireGuard, and lists its local interface addresses.
//   - When there is traffic for a peer without a working direct path, the
//     node sends authenticated disco Pings to the peer's candidate
//     addresses and a CallMeMaybe with its own candidates through DERP, so
//     the peer pings back at the same time and both NATs open.
//   - A Pong proves a direct path. Paths are re-checked every
//     HeartbeatInterval while traffic flows; a path with no Pong for
//     TrustWindow is dropped and traffic falls back to DERP.
//
// Roaming must be disabled on the WireGuard device
// (device.DisableSomeRoamingForBrokenMobileSemantics) so that WireGuard keeps
// sending to the peer's Endpoint and this package keeps choosing the path.
package magicbind

import (
	"crypto/tls"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"slices"
	"sync"
	"sync/atomic"
	"time"

	"golang.zx2c4.com/wireguard/conn"

	"uzek.local/derp/key"
	"uzek.local/derp/stun"
	"uzek.local/meshd/disco"
)

// Timing of path discovery. Variables so that tests can shorten them.
var (
	// HeartbeatInterval is how often the current direct path is pinged
	// while there is traffic.
	HeartbeatInterval = 500 * time.Millisecond
	// TrustWindow is how long a Pong keeps a direct path in use. When it
	// passes without a new Pong, traffic falls back to DERP.
	TrustWindow = 1500 * time.Millisecond
	// DiscoveryInterval is how often a peer without a direct path is
	// probed while there is traffic.
	DiscoveryInterval = 3 * time.Second
	// ActiveTimeout is how long after the last packet a peer counts as
	// active (heartbeats and discovery stop afterwards).
	ActiveTimeout = 45 * time.Second
	// STUNInterval is how often the public address is refreshed.
	STUNInterval = 20 * time.Second
	// interfaceInterval is how often the network interfaces are looked at
	// for a change (a system call that costs milliseconds on Windows).
	interfaceInterval = 250 * time.Millisecond
	// tickInterval drives heartbeats and housekeeping.
	tickInterval = 100 * time.Millisecond
)

// Options configures a Bind.
type Options struct {
	// PrivateKey is the node key (the WireGuard private key). It is also
	// the node's identity on DERP servers.
	PrivateKey key.Private
	// DiscoKey signs path discovery messages.
	DiscoKey key.Private
	// HomeDERP is the URL of the node's DERP server (for example
	// https://derp.example.com:8081/derp). Peers reach the node there.
	HomeDERP string
	// DERPTLS configures TLS to DERP servers (nil: system defaults).
	DERPTLS *tls.Config
	// DERPToken is sent to DERP servers that only relay for known nodes.
	DERPToken string
	// STUNServers are host:port addresses of STUN servers.
	STUNServers []string
	// IncludeLoopback advertises loopback addresses as candidates (for
	// several nodes on one machine, as in tests).
	IncludeLoopback bool
	// ExcludePrefixes are never candidates, neither advertised nor taken
	// from a peer's CallMeMaybe (the mesh's own address ranges, and other
	// overlay networks, so that a peer is never reached through a tunnel).
	ExcludePrefixes []netip.Prefix
	// ExcludeInterfaces are interface name patterns (case-insensitive, *
	// wildcard) whose addresses are never advertised as candidates, such as
	// Docker and WSL bridges that peers cannot reach. Empty: none. meshd's
	// defaults live in its config (Config.GetExcludeInterfaces).
	ExcludeInterfaces []string
	// Logf logs; nil discards.
	Logf func(format string, args ...any)
}

// PeerConfig describes a peer for path discovery.
type PeerConfig struct {
	NodeKey  key.Public
	DiscoKey key.Public
	// DERP is the peer's home DERP URL; empty means our own.
	DERP string
	// Endpoints are candidate addresses known from the control plane.
	Endpoints []netip.AddrPort
}

// Bind implements conn.Bind.
type Bind struct {
	opts     Options
	logf     func(string, ...any)
	nodePub  key.Public
	discoPub key.Public

	blockDirect   atomic.Bool
	blockDirectWG atomic.Bool

	mu        sync.Mutex
	conn4     *net.UDPConn
	conn6     *net.UDPConn
	port      uint16
	closeCh   chan struct{}
	peers     map[key.Public]*peer
	byDisco   map[key.Public]*peer
	endpoints map[key.Public]*Endpoint
	derps     map[string]*derpConn
	derpKeys  map[string]key.Public // pinned relay keys by URL
	stunTx    map[stun.TxID]string
	stunAddrs map[string]netip.AddrPort // STUN server -> address found last
	reflexive map[string]netip.AddrPort
	localEPs  []netip.AddrPort
	lastSTUN  time.Time

	// Network interfaces as last read by maybeRefreshEndpoints.
	lastIfaces time.Time
	ifaceSig   string
	ifaceAddrs []netip.Addr

	// indexes maps our WireGuard session indexes (from handshake messages
	// we send) to the peer, so that transport packets can be attributed to
	// a peer for the handshake watchdog whatever address they come from.
	indexes sync.Map // uint32 -> *wgSession

	derpRecv chan derpPacket

	shutdownOnce sync.Once
	shutdown     chan struct{}
	wg           sync.WaitGroup

	// excludeIfaces are Options.ExcludeInterfaces.
	excludeIfaces []string
}

type derpPacket struct {
	data []byte
	ep   conn.Endpoint
}

var _ conn.Bind = (*Bind)(nil)

// New returns a Bind and starts its background work (DERP connection,
// heartbeats). Call Shutdown when done.
func New(opts Options) *Bind {
	logf := opts.Logf
	if logf == nil {
		logf = func(string, ...any) {}
	}
	b := &Bind{
		opts:          opts,
		logf:          logf,
		nodePub:       opts.PrivateKey.Public(),
		discoPub:      opts.DiscoKey.Public(),
		peers:         make(map[key.Public]*peer),
		byDisco:       make(map[key.Public]*peer),
		endpoints:     make(map[key.Public]*Endpoint),
		derps:         make(map[string]*derpConn),
		stunTx:        make(map[stun.TxID]string),
		stunAddrs:     make(map[string]netip.AddrPort),
		reflexive:     make(map[string]netip.AddrPort),
		derpRecv:      make(chan derpPacket, 1024),
		shutdown:      make(chan struct{}),
		excludeIfaces: slices.Clone(opts.ExcludeInterfaces),
	}
	if opts.HomeDERP != "" {
		b.mu.Lock()
		b.derpConnLocked(opts.HomeDERP)
		b.mu.Unlock()
	}
	b.wg.Add(1)
	go b.run()
	return b
}

// SetDERPServerKeys pins relay keys by URL. New connections to a relay
// with a pinned key fail unless the relay presents that key.
func (b *Bind) SetDERPServerKeys(keys map[string]key.Public) {
	b.mu.Lock()
	defer b.mu.Unlock()
	b.derpKeys = make(map[string]key.Public, len(keys))
	for u, k := range keys {
		b.derpKeys[u] = k
	}
}

func (b *Bind) derpServerKey(url string) key.Public {
	b.mu.Lock()
	defer b.mu.Unlock()
	return b.derpKeys[url]
}

// NodeKey returns the node's public key.
func (b *Bind) NodeKey() key.Public { return b.nodePub }

// DiscoKey returns the node's public disco key.
func (b *Bind) DiscoKey() key.Public { return b.discoPub }

// SetDirectBlocked drops all direct UDP traffic in both directions while
// true, as a UDP-blocking firewall would. For tests and diagnostics.
func (b *Bind) SetDirectBlocked(blocked bool) { b.blockDirect.Store(blocked) }

// SetDirectWireGuardBlocked drops WireGuard packets sent over direct paths
// while true but lets discovery through, like a middlebox that passes small
// packets only. For tests of the handshake watchdog.
func (b *Bind) SetDirectWireGuardBlocked(blocked bool) { b.blockDirectWG.Store(blocked) }

// Open implements conn.Bind.
func (b *Bind) Open(port uint16) ([]conn.ReceiveFunc, uint16, error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.closeCh != nil {
		return nil, 0, conn.ErrBindAlreadyOpen
	}
	select {
	case <-b.shutdown:
		return nil, 0, net.ErrClosed
	default:
	}

	c4, err := listenUDP("udp4", port)
	if err != nil {
		return nil, 0, fmt.Errorf("magicbind: listening on UDP port %d: %w", port, err)
	}
	actual := uint16(c4.LocalAddr().(*net.UDPAddr).Port)
	c6, err := listenUDP("udp6", actual)
	if err != nil {
		b.logf("magicbind: IPv6 UDP unavailable: %v", err)
		c6 = nil
	}

	b.conn4, b.conn6, b.port = c4, c6, actual
	closeCh := make(chan struct{})
	b.closeCh = closeCh
	b.lastSTUN = time.Time{} // re-run STUN on the new socket
	b.localEPs = nil

	fns := []conn.ReceiveFunc{b.makeUDPReceive(c4, closeCh)}
	if c6 != nil {
		fns = append(fns, b.makeUDPReceive(c6, closeCh))
	}
	fns = append(fns, b.makeDERPReceive(closeCh))
	b.logf("magicbind: listening on UDP port %d", actual)
	return fns, actual, nil
}

// Close implements conn.Bind. It closes the UDP sockets; DERP connections
// stay up until Shutdown.
func (b *Bind) Close() error {
	b.mu.Lock()
	defer b.mu.Unlock()
	return b.closeLocked()
}

func (b *Bind) closeLocked() error {
	if b.closeCh == nil {
		return nil
	}
	close(b.closeCh)
	b.closeCh = nil
	var err4, err6 error
	if b.conn4 != nil {
		err4 = b.conn4.Close()
	}
	if b.conn6 != nil {
		err6 = b.conn6.Close()
	}
	b.conn4, b.conn6 = nil, nil
	return errors.Join(err4, err6)
}

// Shutdown closes the Bind and stops its background work.
func (b *Bind) Shutdown() {
	b.shutdownOnce.Do(func() {
		close(b.shutdown)
		b.mu.Lock()
		b.closeLocked()
		for _, d := range b.derps {
			d.close()
		}
		b.mu.Unlock()
		b.wg.Wait()
	})
}

// SetMark implements conn.Bind (not supported).
func (b *Bind) SetMark(uint32) error { return nil }

// BatchSize implements conn.Bind.
func (b *Bind) BatchSize() int { return 1 }

// ParseEndpoint implements conn.Bind: s is a peer's node key in hex.
func (b *Bind) ParseEndpoint(s string) (conn.Endpoint, error) {
	k, err := key.ParsePublicHex(s)
	if err != nil {
		return nil, fmt.Errorf("magicbind: endpoint must be a node key in hex: %w", err)
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	return b.endpointLocked(k), nil
}

func (b *Bind) endpointLocked(k key.Public) *Endpoint {
	ep := b.endpoints[k]
	if ep == nil {
		ep = &Endpoint{key: k, hex: k.Hex()}
		b.endpoints[k] = ep
	}
	return ep
}

func (b *Bind) makeUDPReceive(c *net.UDPConn, closeCh chan struct{}) conn.ReceiveFunc {
	return func(bufs [][]byte, sizes []int, eps []conn.Endpoint) (int, error) {
		for {
			n, ap, err := c.ReadFromUDPAddrPort(bufs[0])
			if err != nil {
				select {
				case <-closeCh:
					return 0, net.ErrClosed
				default:
				}
				if errors.Is(err, net.ErrClosed) {
					return 0, err
				}
				// Windows reports ICMP port unreachable as a read error
				// (WSAECONNRESET) on UDP sockets; it is not fatal.
				time.Sleep(time.Millisecond)
				continue
			}
			if b.blockDirect.Load() || n == 0 {
				continue
			}
			ap = netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port())
			pkt := bufs[0][:n]
			switch {
			case stun.Is(pkt):
				b.handleSTUN(pkt)
				continue
			case disco.Is(pkt):
				b.handleDisco(pkt, discoSource{udp: ap})
				continue
			}
			if wgType(pkt) == wgTransport {
				if s, ok := b.indexes.Load(wgIndex(pkt)); ok {
					s.(*wgSession).confirmed.Store(true)
				}
			}
			sizes[0] = n
			// A fresh value per packet: caching by source address would let
			// spoofed sources grow memory without bound.
			eps[0] = &udpEndpoint{ap: ap}
			return 1, nil
		}
	}
}

func (b *Bind) makeDERPReceive(closeCh chan struct{}) conn.ReceiveFunc {
	return func(bufs [][]byte, sizes []int, eps []conn.Endpoint) (int, error) {
		select {
		case <-closeCh:
			return 0, net.ErrClosed
		case p := <-b.derpRecv:
			sizes[0] = copy(bufs[0], p.data)
			eps[0] = p.ep
			return 1, nil
		}
	}
}

// Send implements conn.Bind.
func (b *Bind) Send(bufs [][]byte, ep conn.Endpoint) error {
	switch e := ep.(type) {
	case *Endpoint:
		return b.sendToPeer(e.key, bufs)
	case *udpEndpoint:
		for _, buf := range bufs {
			if err := b.sendUDP(e.ap, buf); err != nil {
				return err
			}
		}
		return nil
	}
	return conn.ErrWrongEndpointType
}

func (b *Bind) sendToPeer(k key.Public, bufs [][]byte) error {
	now := time.Now()
	b.mu.Lock()
	p := b.peers[k]
	if p == nil {
		b.mu.Unlock()
		return nil // removed peer: drop, as a dead UDP path would
	}
	p.lastSend = now
	var sessions []*wgSession
	for _, buf := range bufs {
		if t := wgType(buf); t == wgInitiation || t == wgResponse {
			s := &wgSession{p: p, at: now}
			b.indexes.Store(wgIndex(buf), s)
			sessions = append(sessions, s)
		}
	}
	addr, direct := p.directAddr(now)
	if direct {
		for _, s := range sessions {
			if !p.checkWatchdog(now, s) {
				b.logf("magicbind: direct path to %s at %s carries no WireGuard traffic, using DERP for %v", k.ShortString(), addr, DirectBanDuration)
				direct = false
				break
			}
		}
	}
	var dc *derpConn
	var lastResort netip.AddrPort
	discover := false
	if !direct {
		dc = b.derpConnLocked(p.derpURL(b.opts.HomeDERP))
		if dc == nil || !dc.isConnected() {
			lastResort = p.lastWorking()
		}
		discover = now.Sub(p.lastDiscovery) >= DiscoveryInterval
		if discover {
			p.lastDiscovery = now
		}
	}
	b.mu.Unlock()

	if discover {
		go b.discover(k)
	}
	if direct {
		for _, buf := range bufs {
			if err := b.sendUDP(addr, buf); err != nil {
				return err
			}
		}
		return nil
	}
	if lastResort.IsValid() {
		for _, buf := range bufs {
			if err := b.sendUDP(lastResort, buf); err != nil {
				return err
			}
		}
	}
	if dc == nil {
		if lastResort.IsValid() {
			return nil
		}
		return errors.New("magicbind: no direct path and no DERP server for peer")
	}
	// Also when it is down: it may be about to come back, and WireGuard drops
	// what arrives twice.
	for _, buf := range bufs {
		dc.send(k, buf)
	}
	return nil
}

func (b *Bind) sendUDP(ap netip.AddrPort, pkt []byte) error {
	if b.blockDirect.Load() || (b.blockDirectWG.Load() && wgType(pkt) != 0) {
		return nil
	}
	b.mu.Lock()
	c := b.conn4
	if ap.Addr().Is6() {
		c = b.conn6
	}
	b.mu.Unlock()
	if c == nil {
		return nil
	}
	_, err := c.WriteToUDPAddrPort(pkt, ap)
	if err != nil && errors.Is(err, net.ErrClosed) {
		return net.ErrClosed
	}
	// Other errors (unreachable network, no route) only mean this path does
	// not work; discovery will move traffic to another one.
	return nil
}

// SetPeers replaces the set of peers.
func (b *Bind) SetPeers(cfgs []PeerConfig) {
	b.mu.Lock()
	defer b.mu.Unlock()
	keep := make(map[key.Public]bool, len(cfgs))
	// A disco key that several peers claim cannot tell them apart: such
	// peers get no direct path (DERP only) rather than one stealing the
	// other's path messages.
	discoUses := make(map[key.Public]int, len(cfgs))
	for _, c := range cfgs {
		if !c.DiscoKey.IsZero() {
			discoUses[c.DiscoKey]++
		}
	}
	for _, c := range cfgs {
		keep[c.NodeKey] = true
		p := b.peers[c.NodeKey]
		if p == nil {
			p = newPeer(c.NodeKey, b.endpointLocked(c.NodeKey))
			b.peers[c.NodeKey] = p
		}
		if discoUses[c.DiscoKey] > 1 || c.DiscoKey == b.discoPub {
			if p.hasDisco || p.discoKey != c.DiscoKey {
				b.logf("magicbind: peer %s shares its disco key with another node; DERP only", c.NodeKey.ShortString())
			}
			b.dropDiscoLocked(p)
			p.discoKey = c.DiscoKey
		} else if p.discoKey != c.DiscoKey || (!p.hasDisco && !c.DiscoKey.IsZero()) {
			b.dropDiscoLocked(p)
			p.discoKey = c.DiscoKey
			p.hasDisco = false
			p.resetPaths()
			if !c.DiscoKey.IsZero() {
				sh, err := b.opts.DiscoKey.Shared(c.DiscoKey)
				if err != nil {
					b.logf("magicbind: peer %s has an unusable disco key (%v); DERP only", c.NodeKey.ShortString(), err)
				} else {
					p.shared, p.hasDisco = sh, true
				}
			}
		}
		if p.hasDisco {
			b.byDisco[c.DiscoKey] = p
		}
		p.derp = c.DERP
		p.setConfigEndpoints(c.Endpoints)
	}
	for k, p := range b.peers {
		if !keep[k] {
			b.dropDiscoLocked(p)
			delete(b.peers, k)
		}
	}
}

// dropDiscoLocked forgets p's disco state (and its index entry, if it is
// p's).
func (b *Bind) dropDiscoLocked(p *peer) {
	if b.byDisco[p.discoKey] == p {
		delete(b.byDisco, p.discoKey)
	}
	p.hasDisco = false
	p.resetPaths()
}

func (b *Bind) run() {
	defer b.wg.Done()
	t := time.NewTicker(tickInterval)
	defer t.Stop()
	for {
		select {
		case <-b.shutdown:
			return
		case now := <-t.C:
			b.pruneIndexes(now)
			b.maybeRefreshEndpoints(now)
			b.heartbeat(now)
			b.closeIdleDERPs(now)
		}
	}
}

// pruneIndexes forgets session indexes older than any WireGuard session can
// live (keys are rejected after 180 s).
func (b *Bind) pruneIndexes(now time.Time) {
	b.indexes.Range(func(k, v any) bool {
		if now.Sub(v.(*wgSession).at) > 4*time.Minute {
			b.indexes.Delete(k)
		}
		return true
	})
}
