// Package engine runs a WireGuard device (wireguard-go) on top of
// magicbind, so that peers are reached directly or through DERP.
package engine

import (
	"bufio"
	"crypto/tls"
	"errors"
	"fmt"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"golang.zx2c4.com/wireguard/device"
	"golang.zx2c4.com/wireguard/tun"
	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/key"
	"uzek.local/meshd/filter"
	"uzek.local/meshd/magicbind"
)

// DefaultMTU leaves room for WireGuard overhead on IPv6 paths and DERP.
const DefaultMTU = 1280

// Config configures an Engine.
type Config struct {
	PrivateKey key.Private
	DiscoKey   key.Private
	// ListenPort is the UDP port for WireGuard and discovery (0: random).
	ListenPort uint16
	// Addresses are this node's mesh addresses (for example 100.64.0.1/32).
	Addresses []netip.Prefix
	MTU       int

	HomeDERP     string
	DERPInsecure bool // skip TLS verification (self-signed test servers)
	DERPToken    string
	STUNServers  []string

	// IncludeLoopback advertises loopback candidates (several nodes on one
	// machine).
	IncludeLoopback bool
	// MeshPrefixes are never used as direct path candidates (ours or a
	// peer's); defaults to the CGNAT range, the mesh ULA range and
	// Tailscale's ULA range.
	MeshPrefixes []netip.Prefix
	// ExcludeInterfaces are interface name patterns (case-insensitive, *
	// wildcard) whose addresses should not be advertised as candidates.
	// Passed to magicbind.Options.
	ExcludeInterfaces []string

	// Filter, when set, applies the control plane's ACL to packets from
	// peers (nil lets every packet from a configured peer in).
	Filter *filter.Filter

	// Router, for a system TUN device, puts Addresses and the peers'
	// prefixes on it; the engine closes it. nil for netstack.
	Router Router

	Logf func(format string, args ...any)
	// Verbose enables wireguard-go's verbose log.
	Verbose bool
}

// Router configures a system TUN device (see package ostun).
type Router interface {
	Set(addrs, routes []netip.Prefix) error
	Close() error
}

// Peer is a mesh peer.
type Peer struct {
	NodeKey    key.Public
	DiscoKey   key.Public
	AllowedIPs []netip.Prefix
	DERP       string
	Endpoints  []netip.AddrPort
	Name       string
}

// Engine is a running mesh node.
type Engine struct {
	cfg  Config
	logf func(string, ...any)
	tun  tun.Device
	bind *magicbind.Bind
	dev  *device.Device

	mu     sync.Mutex
	peers  map[key.Public]Peer
	routes []netip.Prefix
}

// Default mesh ranges: Carrier-grade NAT space (like Tailscale) and a ULA
// prefix for IPv6.
var (
	CGNATPrefix   = netip.MustParsePrefix("100.64.0.0/10")
	MeshULAPrefix = netip.MustParsePrefix("fd7a:7a6b:6d73::/48")
	// TailscaleULAPrefix holds Tailscale's IPv6 addresses. A "direct" path
	// to such an address runs inside the Tailscale tunnel (seen in the
	// two-PC field test), so it is never a candidate either.
	TailscaleULAPrefix = netip.MustParsePrefix("fd7a:115c:a1e0::/48")
)

// DefaultMeshPrefixes is Config.MeshPrefixes when it is nil.
func DefaultMeshPrefixes() []netip.Prefix {
	return []netip.Prefix{CGNATPrefix, MeshULAPrefix, TailscaleULAPrefix}
}

// NewNetstack starts an Engine whose network stack runs in this process
// (gVisor netstack): no TUN device and no administrator rights are needed.
// The returned Net dials and listens on the mesh addresses.
func NewNetstack(cfg Config) (*Engine, *netstack.Net, error) {
	var addrs []netip.Addr
	for _, p := range cfg.Addresses {
		addrs = append(addrs, p.Addr())
	}
	mtu := cfg.MTU
	if mtu == 0 {
		mtu = DefaultMTU
	}
	tdev, tnet, err := netstack.CreateNetTUN(addrs, nil, mtu)
	if err != nil {
		return nil, nil, fmt.Errorf("creating netstack: %w", err)
	}
	e, err := New(cfg, tdev) // closes tdev on failure
	if err != nil {
		return nil, nil, err
	}
	return e, tnet, nil
}

// New starts an Engine on tdev and takes ownership of it (and of
// cfg.Router): both are closed with the engine or when New fails. With a
// system TUN device, cfg.Router configures its addresses and routes.
func New(cfg Config, tdev tun.Device) (*Engine, error) {
	if cfg.PrivateKey.IsZero() || cfg.DiscoKey.IsZero() {
		tdev.Close()
		if cfg.Router != nil {
			cfg.Router.Close()
		}
		return nil, errors.New("engine: private and disco keys are required")
	}
	logf := cfg.Logf
	if logf == nil {
		logf = func(string, ...any) {}
	}
	if cfg.MeshPrefixes == nil {
		cfg.MeshPrefixes = DefaultMeshPrefixes()
	}
	if cfg.Filter != nil {
		tdev = filter.Wrap(tdev, cfg.Filter)
	}
	var tlsCfg *tls.Config
	if cfg.DERPInsecure {
		tlsCfg = &tls.Config{InsecureSkipVerify: true} //nolint:gosec // opt-in for self-signed test relays
	}
	bind := magicbind.New(magicbind.Options{
		PrivateKey:        cfg.PrivateKey,
		DiscoKey:          cfg.DiscoKey,
		HomeDERP:          cfg.HomeDERP,
		DERPTLS:           tlsCfg,
		DERPToken:         cfg.DERPToken,
		STUNServers:       cfg.STUNServers,
		IncludeLoopback:   cfg.IncludeLoopback,
		ExcludePrefixes:   cfg.MeshPrefixes,
		ExcludeInterfaces: cfg.ExcludeInterfaces,
		Logf:              logf,
	})

	level := device.LogLevelError
	if cfg.Verbose {
		level = device.LogLevelVerbose
	}
	wgLog := &device.Logger{
		Verbosef: func(f string, a ...any) {
			if level >= device.LogLevelVerbose {
				logf("wireguard: "+f, a...)
			}
		},
		Errorf: func(f string, a ...any) { logf("wireguard: "+f, a...) },
	}
	dev := device.NewDevice(tdev, bind, wgLog)
	// WireGuard must keep sending to the peer's Endpoint; magicbind picks
	// the path. Must run before peers are added.
	dev.DisableSomeRoamingForBrokenMobileSemantics()

	conf := fmt.Sprintf("private_key=%s\nlisten_port=%d\n", cfg.PrivateKey.Hex(), cfg.ListenPort)
	if err := dev.IpcSet(conf); err != nil {
		dev.Close()
		bind.Shutdown()
		return nil, fmt.Errorf("engine: configuring device: %w", err)
	}
	if err := dev.Up(); err != nil {
		dev.Close()
		bind.Shutdown()
		return nil, fmt.Errorf("engine: bringing device up: %w", err)
	}
	if cfg.Router != nil {
		if err := cfg.Router.Set(slices.Clone(cfg.Addresses), nil); err != nil {
			dev.Close()
			bind.Shutdown()
			cfg.Router.Close()
			return nil, fmt.Errorf("engine: configuring the interface: %w", err)
		}
	}
	return &Engine{
		cfg:   cfg,
		logf:  logf,
		tun:   tdev,
		bind:  bind,
		dev:   dev,
		peers: make(map[key.Public]Peer),
	}, nil
}

// Bind returns the engine's magicbind (for diagnostics and tests).
func (e *Engine) Bind() *magicbind.Bind { return e.bind }

// NodeKey returns the node's public key.
func (e *Engine) NodeKey() key.Public { return e.bind.NodeKey() }

// DiscoKey returns the node's public disco key.
func (e *Engine) DiscoKey() key.Public { return e.bind.DiscoKey() }

// Addresses returns the node's mesh addresses.
func (e *Engine) Addresses() []netip.Prefix { return slices.Clone(e.cfg.Addresses) }

// LocalEndpoints returns the addresses peers may reach this node at
// (interface addresses and the STUN-discovered public address).
func (e *Engine) LocalEndpoints() []netip.AddrPort { return e.bind.LocalEndpoints() }

// SetDERPServerKeys pins relay keys by URL.
func (e *Engine) SetDERPServerKeys(keys map[string]key.Public) { e.bind.SetDERPServerKeys(keys) }

// SetPeers replaces the peer set. Existing WireGuard sessions of peers that
// stay are kept.
func (e *Engine) SetPeers(peers []Peer) error {
	e.mu.Lock()
	defer e.mu.Unlock()

	next := make(map[key.Public]Peer, len(peers))
	cfgs := make([]magicbind.PeerConfig, 0, len(peers))
	for _, p := range peers {
		if p.NodeKey == e.bind.NodeKey() {
			continue
		}
		next[p.NodeKey] = p
		cfgs = append(cfgs, magicbind.PeerConfig{
			NodeKey:   p.NodeKey,
			DiscoKey:  p.DiscoKey,
			DERP:      p.DERP,
			Endpoints: p.Endpoints,
		})
	}

	var sb strings.Builder
	for k := range e.peers {
		if _, ok := next[k]; !ok {
			fmt.Fprintf(&sb, "public_key=%s\nremove=true\n", k.Hex())
		}
	}
	for k, p := range next {
		old, existed := e.peers[k]
		if existed && slices.Equal(old.AllowedIPs, p.AllowedIPs) {
			continue
		}
		fmt.Fprintf(&sb, "public_key=%s\nreplace_allowed_ips=true\n", k.Hex())
		for _, ip := range p.AllowedIPs {
			fmt.Fprintf(&sb, "allowed_ip=%s\n", ip.Masked())
		}
		if !existed {
			fmt.Fprintf(&sb, "endpoint=%s\n", k.Hex())
		}
	}
	// Path discovery must know new peers before WireGuard sends to them.
	e.bind.SetPeers(cfgs)
	if sb.Len() > 0 {
		if err := e.dev.IpcSet(sb.String()); err != nil {
			return fmt.Errorf("engine: updating peers: %w", err)
		}
	}
	e.peers = next

	if e.cfg.Router != nil {
		var routes []netip.Prefix
		for _, p := range next {
			for _, ip := range p.AllowedIPs {
				routes = append(routes, ip.Masked())
			}
		}
		slices.SortFunc(routes, func(a, b netip.Prefix) int {
			if c := a.Addr().Compare(b.Addr()); c != 0 {
				return c
			}
			return a.Bits() - b.Bits()
		})
		routes = slices.Compact(routes)
		if !slices.Equal(routes, e.routes) {
			if err := e.cfg.Router.Set(slices.Clone(e.cfg.Addresses), routes); err != nil {
				return fmt.Errorf("engine: routes: %w", err)
			}
			e.routes = routes
		}
	}
	return nil
}

// peerByAddr returns the peer that owns mesh address a. e.mu must be held.
func (e *Engine) peerByAddr(a netip.Addr) (Peer, bool) {
	for _, p := range e.peers {
		for _, ip := range p.AllowedIPs {
			if ip.Contains(a) {
				return p, true
			}
		}
	}
	return Peer{}, false
}

// IsPeerAddr reports whether a is a peer's mesh address.
func (e *Engine) IsPeerAddr(a netip.Addr) bool {
	e.mu.Lock()
	defer e.mu.Unlock()
	_, ok := e.peerByAddr(a)
	return ok
}

// PathTo returns the path traffic to mesh address a takes now
// (magicbind.PathDirect, PathDERP or PathNone) and, for a direct path, the
// peer's UDP address.
func (e *Engine) PathTo(a netip.Addr) (path, addr string) {
	e.mu.Lock()
	p, ok := e.peerByAddr(a)
	e.mu.Unlock()
	if !ok {
		return magicbind.PathNone, ""
	}
	for _, ps := range e.bind.Status().Peers {
		if ps.NodeKey == p.NodeKey {
			if ps.Path == magicbind.PathDirect {
				return ps.Path, ps.Addr.String()
			}
			return ps.Path, ""
		}
	}
	return magicbind.PathNone, ""
}

// PeerStatus combines WireGuard and path state for one peer.
type PeerStatus struct {
	magicbind.PeerStatus
	Name          string         `json:"name,omitempty"`
	AllowedIPs    []netip.Prefix `json:"allowed_ips"`
	LastHandshake time.Time      `json:"last_handshake,omitempty"`
	RxBytes       uint64         `json:"rx_bytes"`
	TxBytes       uint64         `json:"tx_bytes"`
}

// Status is a snapshot of the engine.
type Status struct {
	NodeKey   key.Public             `json:"node_key"`
	DiscoKey  key.Public             `json:"disco_key"`
	Addresses []netip.Prefix         `json:"addresses"`
	Port      uint16                 `json:"port"`
	Endpoints []netip.AddrPort       `json:"endpoints"`
	DERP      []magicbind.DERPStatus `json:"derp"`
	Peers     []PeerStatus           `json:"peers"`
}

// Status returns a snapshot of the engine's state.
func (e *Engine) Status() Status {
	bs := e.bind.Status()
	wg := e.wgPeerStats()
	e.mu.Lock()
	defer e.mu.Unlock()
	st := Status{
		NodeKey:   bs.NodeKey,
		DiscoKey:  bs.DiscoKey,
		Addresses: e.cfg.Addresses,
		Port:      bs.Port,
		Endpoints: bs.Endpoints,
		DERP:      bs.DERP,
	}
	for _, ps := range bs.Peers {
		p := e.peers[ps.NodeKey]
		s := wg[ps.NodeKey]
		st.Peers = append(st.Peers, PeerStatus{
			PeerStatus:    ps,
			Name:          p.Name,
			AllowedIPs:    p.AllowedIPs,
			LastHandshake: s.lastHandshake,
			RxBytes:       s.rx,
			TxBytes:       s.tx,
		})
	}
	return st
}

type wgStats struct {
	lastHandshake time.Time
	rx, tx        uint64
}

func (e *Engine) wgPeerStats() map[key.Public]wgStats {
	out := make(map[key.Public]wgStats)
	text, err := e.dev.IpcGet()
	if err != nil {
		return out
	}
	var cur key.Public
	var have bool
	var sec, nsec int64
	sc := bufio.NewScanner(strings.NewReader(text))
	for sc.Scan() {
		k, v, ok := strings.Cut(sc.Text(), "=")
		if !ok {
			continue
		}
		switch k {
		case "public_key":
			pk, err := key.ParsePublicHex(v)
			cur, have = pk, err == nil
			sec, nsec = 0, 0
		case "last_handshake_time_sec":
			sec, _ = strconv.ParseInt(v, 10, 64)
		case "last_handshake_time_nsec":
			nsec, _ = strconv.ParseInt(v, 10, 64)
			if have && (sec != 0 || nsec != 0) {
				s := out[cur]
				s.lastHandshake = time.Unix(sec, nsec)
				out[cur] = s
			}
		case "rx_bytes":
			if have {
				s := out[cur]
				s.rx, _ = strconv.ParseUint(v, 10, 64)
				out[cur] = s
			}
		case "tx_bytes":
			if have {
				s := out[cur]
				s.tx, _ = strconv.ParseUint(v, 10, 64)
				out[cur] = s
			}
		}
	}
	return out
}

// Close stops the engine.
func (e *Engine) Close() error {
	e.dev.Close() // closes the TUN device and the bind's sockets
	e.bind.Shutdown()
	if e.cfg.Router != nil {
		e.cfg.Router.Close()
	}
	return nil
}
