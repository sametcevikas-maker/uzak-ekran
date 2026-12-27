package control

import (
	"context"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"time"

	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/filter"
)

// Options configures a Node.
type Options struct {
	Client *Client

	// NodeKey is the current WireGuard key; RotateKey replaces it.
	NodeKey  key.Private
	DiscoKey key.Private
	// SaveNodeKey and SaveDiscoKey store replaced keys (nil: not stored).
	SaveNodeKey  func(key.Private) error
	SaveDiscoKey func(key.Private) error
	// StateDir keeps the last assigned addresses, so that they survive a
	// control plane restart; empty disables that.
	StateDir string

	Hostname string
	OS       string
	Version  string

	// DERPURL, when set, overrides the home relay from the DERP map.
	DERPURL      string
	DERPInsecure bool
	STUNServers  []string

	// Engine is the template for the engine (port, MTU, logging); keys,
	// addresses, DERP and the filter are filled in.
	Engine engine.Config
	// NewEngine starts an engine (for example engine.NewNetstack).
	NewEngine func(engine.Config) (*engine.Engine, error)
	// OnEngine is called when an engine starts (and with nil when it
	// stops), for the status API.
	OnEngine func(*engine.Engine)

	Logf func(format string, args ...any)
}

// State is the control plane side of the node for the status API.
type State struct {
	Connected  bool      `json:"connected"`
	NodeID     string    `json:"node_id,omitempty"`
	Name       string    `json:"name,omitempty"`
	MapVersion uint64    `json:"map_version"`
	KeyExpiry  time.Time `json:"key_expiry"`
	HomeDERP   string    `json:"home_derp,omitempty"`
	Peers      int       `json:"peers"`
	LastError  string    `json:"last_error,omitempty"`
	// PendingApproval: logged in, but a panel user has not approved the
	// node yet, so the engine is stopped.
	PendingApproval bool `json:"pending_approval,omitempty"`
}

// MeshDisabledRetry is how long a node waits after the control plane says
// the mesh is off.
var MeshDisabledRetry = 10 * time.Minute

// Node keeps a mesh node in step with the control plane.
type Node struct {
	opts   Options
	logf   func(string, ...any)
	filter *filter.Filter

	mu    sync.Mutex
	state State

	rep reporter

	// Owned by Run.
	nodeKey    key.Private
	discoKey   key.Private
	eng        *engine.Engine
	engAddrs   []netip.Prefix
	engHome    string
	engKey     key.Public
	engDisco   key.Public
	homeRegion int
	keyExpiry  time.Time
	keyLogin   time.Time
	addrs      []string
}

// New returns a Node; call Run.
func New(opts Options) *Node {
	logf := opts.Logf
	if logf == nil {
		logf = func(string, ...any) {}
	}
	return &Node{opts: opts, logf: logf, filter: filter.New(), nodeKey: opts.NodeKey, discoKey: opts.DiscoKey}
}

// State returns the node's control plane state.
func (n *Node) State() State {
	n.mu.Lock()
	defer n.mu.Unlock()
	return n.state
}

// Filter returns the packet filter (for counters).
func (n *Node) Filter() *filter.Filter { return n.filter }

func (n *Node) setState(fn func(*State)) {
	n.mu.Lock()
	defer n.mu.Unlock()
	fn(&n.state)
}

// errRelogin ends a poll loop and starts a new login.
var errRelogin = errors.New("login again")

// Run logs in and follows the network map until ctx ends. Errors from the
// control plane do not stop a running engine: peers stay reachable with
// the last map while the control plane is away.
func (n *Node) Run(ctx context.Context) error {
	defer n.stopEngine()
	backoff := time.Second
	for ctx.Err() == nil {
		err := n.session(ctx)
		if ctx.Err() != nil {
			break
		}
		if errors.Is(err, errRelogin) {
			backoff = time.Second
			continue
		}
		wait := backoff
		if IsCode(err, "mesh_disabled") {
			// The administrator turned the mesh off (or never set an
			// enrollment key): leave the mesh and check back rarely.
			n.stopEngine()
			wait = MeshDisabledRetry
		}
		n.setState(func(s *State) { s.Connected, s.LastError = false, err.Error() })
		n.logf("control: %v (retrying in %v)", err, wait)
		select {
		case <-ctx.Done():
		case <-time.After(wait):
		}
		backoff = min(backoff*2, time.Minute)
	}
	return ctx.Err()
}

// session is one login followed by polls.
func (n *Node) session(ctx context.Context) error {
	nm, err := n.login(ctx)
	if err != nil {
		return err
	}
	if err := n.apply(nm); err != nil {
		return err
	}
	version := nm.Version
	lastEPs := n.endpoints()
	for {
		n.maybeReport(ctx)
		if n.rotationDue() {
			n.logf("control: node key expires %s; rotating", n.keyExpiry.Format(time.RFC3339))
			if err := n.rotateKey(); err != nil {
				return err
			}
			return errRelogin
		}
		nm, err := n.poll(ctx, version, &lastEPs)
		switch {
		case err == nil:
		case IsCode(err, "login_required"), IsCode(err, "node_unknown"):
			return errRelogin
		case IsCode(err, "key_expired"):
			if err := n.rotateKey(); err != nil {
				return err
			}
			return errRelogin
		default:
			return err
		}
		if nm == nil || nm.Unchanged {
			continue
		}
		if err := n.apply(nm); err != nil {
			return err
		}
		version = nm.Version
	}
}

// poll long-polls, cutting the poll short when the node's endpoints
// change so that the control plane learns them quickly. It returns nil
// for such a cut-short poll.
func (n *Node) poll(ctx context.Context, version uint64, lastEPs *[]string) (*NetMap, error) {
	pctx, cancel := context.WithCancel(ctx)
	defer cancel()
	type result struct {
		nm  *NetMap
		err error
	}
	ch := make(chan result, 1)
	eps := *lastEPs
	req := PollRequest{Version: version, NodeKey: n.nodeKey.Public().String(), Endpoints: eps, HomeDERP: n.homeRegion}
	go func() {
		nm, err := n.opts.Client.Poll(pctx, req)
		ch <- result{nm, err}
	}()
	tick := time.NewTicker(2 * time.Second)
	defer tick.Stop()
	for {
		select {
		case r := <-ch:
			if r.err == nil {
				n.setState(func(s *State) { s.Connected, s.LastError = true, "" })
			}
			return r.nm, r.err
		case <-tick.C:
			n.maybeReport(ctx)
			if cur := n.endpoints(); !slices.Equal(cur, eps) {
				*lastEPs = cur
				cancel()
				<-ch
				return nil, nil
			}
		case <-ctx.Done():
			return nil, ctx.Err()
		}
	}
}

func (n *Node) endpoints() []string {
	if n.eng == nil {
		return nil
	}
	var out []string
	for _, ap := range n.eng.LocalEndpoints() {
		out = append(out, ap.String())
	}
	slices.Sort(out)
	return out
}

func (n *Node) login(ctx context.Context) (*NetMap, error) {
	for range 3 {
		req := LoginRequest{
			NodeKey:            n.nodeKey.Public().String(),
			DiscoKey:           n.discoKey.Public().String(),
			Hostname:           n.opts.Hostname,
			OS:                 n.opts.OS,
			Version:            n.opts.Version,
			RequestedAddresses: n.requestedAddresses(),
			Endpoints:          n.endpoints(),
			HomeDERP:           n.homeRegion,
		}
		nm, err := n.opts.Client.Login(ctx, req)
		switch {
		case err == nil:
			if nm.Self == nil {
				return nil, errors.New("control: login answer has no self node")
			}
			if n.engKey != n.nodeKey.Public() || n.keyLogin.IsZero() {
				n.keyLogin = time.Now()
			}
			return nm, nil
		case IsCode(err, "key_expired"), IsCode(err, "key_in_use"):
			n.logf("control: %v; generating a new node key", err)
			if err := n.rotateKey(); err != nil {
				return nil, err
			}
		case IsCode(err, "disco_key_in_use"):
			n.logf("control: %v; generating a new disco key", err)
			k := key.NewPrivate()
			if n.opts.SaveDiscoKey != nil {
				if err := n.opts.SaveDiscoKey(k); err != nil {
					return nil, fmt.Errorf("saving new disco key: %w", err)
				}
			}
			n.discoKey = k
		default:
			return nil, err
		}
	}
	return nil, errors.New("control: login kept failing after new node keys")
}

func (n *Node) rotateKey() error {
	k := key.NewPrivate()
	if n.opts.SaveNodeKey != nil {
		if err := n.opts.SaveNodeKey(k); err != nil {
			return fmt.Errorf("saving new node key: %w", err)
		}
	}
	n.nodeKey = k
	n.keyLogin = time.Time{}
	return nil
}

// rotationDue: rotate when a third of the key's lifetime (at most 7 days)
// is left.
func (n *Node) rotationDue() bool {
	if n.keyExpiry.IsZero() || n.keyLogin.IsZero() {
		return false
	}
	life := n.keyExpiry.Sub(n.keyLogin)
	margin := min(life/3, 7*24*time.Hour)
	return time.Now().After(n.keyExpiry.Add(-margin))
}

func (n *Node) addrFile() string {
	if n.opts.StateDir == "" {
		return ""
	}
	return filepath.Join(n.opts.StateDir, "addresses")
}

func (n *Node) requestedAddresses() []string {
	if n.addrs != nil {
		return n.addrs
	}
	if f := n.addrFile(); f != "" {
		if b, err := os.ReadFile(f); err == nil {
			return strings.Fields(string(b))
		}
	}
	return nil
}

func parsePrefixes(ss []string) ([]netip.Prefix, error) {
	out := make([]netip.Prefix, 0, len(ss))
	for _, s := range ss {
		p, err := netip.ParsePrefix(s)
		if err != nil {
			return nil, err
		}
		out = append(out, p)
	}
	return out, nil
}

// derpView resolves the DERP map for this node.
type derpView struct {
	home       string
	homeRegion int
	insecure   bool
	stun       []string
	keys       map[string]key.Public
	regionURL  map[int]string
}

func (n *Node) resolveDERP(m *DERPMap) derpView {
	v := derpView{keys: map[string]key.Public{}, regionURL: map[int]string{}, insecure: n.opts.DERPInsecure}
	stun := slices.Clone(n.opts.STUNServers)
	if m != nil {
		for _, r := range m.Regions {
			for i, d := range r.Nodes {
				if i == 0 {
					v.regionURL[r.RegionID] = d.URL
				}
				if d.PublicKey != "" {
					if k, err := key.ParsePublic(d.PublicKey); err == nil {
						v.keys[d.URL] = k
					}
				}
			}
		}
		v.home = v.regionURL[m.HomeRegion]
		v.homeRegion = m.HomeRegion
		stun = append(stun, m.STUNServers...)
	}
	if n.opts.DERPURL != "" {
		v.home, v.homeRegion = n.opts.DERPURL, 0
		for id, u := range v.regionURL {
			if u == n.opts.DERPURL {
				v.homeRegion = id
			}
		}
	}
	if m != nil {
		for _, r := range m.Regions {
			for _, d := range r.Nodes {
				if d.URL == v.home {
					v.insecure = v.insecure || d.Insecure
					if d.STUN != "" {
						stun = append([]string{d.STUN}, stun...)
					}
				}
			}
		}
	}
	slices.Sort(stun)
	v.stun = slices.Compact(stun)
	return v
}

// apply brings the engine in line with nm.
func (n *Node) apply(nm *NetMap) error {
	addrs, err := parsePrefixes(nm.Self.Addresses)
	if err != nil || len(addrs) == 0 {
		return fmt.Errorf("control: bad self addresses %v", nm.Self.Addresses)
	}
	if !slices.Equal(n.addrs, nm.Self.Addresses) {
		n.addrs = slices.Clone(nm.Self.Addresses)
		if f := n.addrFile(); f != "" {
			_ = os.WriteFile(f, []byte(strings.Join(n.addrs, "\n")+"\n"), 0o600)
		}
	}
	if !nm.Self.KeyExpiry.IsZero() {
		n.keyExpiry = nm.Self.KeyExpiry
	}
	wasPending := n.State().PendingApproval
	if nm.Self.PendingApproval {
		// Not let into the mesh yet: no tunnel, keep polling until the
		// approval arrives as a newer map.
		n.stopEngine()
		if !wasPending {
			n.logf("control: %s (%v) is waiting for approval in the panel (Mesh Ağı)", nm.Self.Name, nm.Self.Addresses)
		}
		n.setState(func(s *State) {
			s.Connected, s.LastError = true, ""
			s.NodeID, s.Name = nm.Self.NodeID, nm.Self.Name
			s.MapVersion = nm.Version
			s.KeyExpiry = n.keyExpiry
			s.HomeDERP, s.Peers = "", 0
			s.PendingApproval = true
		})
		return nil
	}
	if wasPending {
		n.logf("control: approved; joining the mesh")
	}
	dv := n.resolveDERP(nm.DERPMap)
	if dv.home == "" {
		return errors.New("control: the DERP map has no home relay")
	}
	n.homeRegion = dv.homeRegion

	if n.eng == nil || !slices.Equal(n.engAddrs, addrs) || n.engHome != dv.home || n.engKey != n.nodeKey.Public() || n.engDisco != n.discoKey.Public() {
		n.stopEngine()
		cfg := n.opts.Engine
		cfg.PrivateKey, cfg.DiscoKey = n.nodeKey, n.discoKey
		cfg.Addresses = addrs
		cfg.HomeDERP = dv.home
		cfg.DERPInsecure = dv.insecure
		cfg.STUNServers = dv.stun
		cfg.Filter = n.filter
		eng, err := n.opts.NewEngine(cfg)
		if err != nil {
			return fmt.Errorf("starting engine: %w", err)
		}
		n.eng, n.engAddrs, n.engHome, n.engKey, n.engDisco = eng, addrs, dv.home, n.nodeKey.Public(), n.discoKey.Public()
		n.logf("control: engine up as %s (%v), home DERP %s", nm.Self.Name, nm.Self.Addresses, dv.home)
		if n.opts.OnEngine != nil {
			n.opts.OnEngine(eng)
		}
	}
	n.eng.SetDERPServerKeys(dv.keys)

	n.filter.SetLocal(addrs)
	n.filter.SetRules(filterRules(nm.PacketFilter, n.logf))

	peers := make([]engine.Peer, 0, len(nm.Peers))
	for _, p := range nm.Peers {
		ep, err := toEnginePeer(p, dv)
		if err != nil {
			n.logf("control: skipping peer %s: %v", p.NodeID, err)
			continue
		}
		peers = append(peers, ep)
	}
	if err := n.eng.SetPeers(peers); err != nil {
		return err
	}
	n.setState(func(s *State) {
		s.Connected, s.LastError = true, ""
		s.NodeID, s.Name = nm.Self.NodeID, nm.Self.Name
		s.MapVersion = nm.Version
		s.KeyExpiry = n.keyExpiry
		s.HomeDERP = dv.home
		s.Peers = len(peers)
		s.PendingApproval = false
	})
	return nil
}

func (n *Node) stopEngine() {
	if n.eng == nil {
		return
	}
	if n.opts.OnEngine != nil {
		n.opts.OnEngine(nil)
	}
	n.eng.Close()
	n.eng = nil
}

func toEnginePeer(p PeerNode, dv derpView) (engine.Peer, error) {
	nk, err := key.ParsePublic(p.NodeKey)
	if err != nil {
		return engine.Peer{}, fmt.Errorf("node key: %w", err)
	}
	dk, err := key.ParsePublic(p.DiscoKey)
	if err != nil {
		return engine.Peer{}, fmt.Errorf("disco key: %w", err)
	}
	allowed, err := parsePrefixes(p.AllowedIPs)
	if err != nil {
		return engine.Peer{}, fmt.Errorf("allowed ips: %w", err)
	}
	var eps []netip.AddrPort
	for _, s := range p.Endpoints {
		if ap, err := netip.ParseAddrPort(s); err == nil {
			eps = append(eps, ap)
		}
	}
	derpURL := dv.regionURL[p.HomeDERP]
	if derpURL == dv.home {
		derpURL = "" // our own relay
	}
	return engine.Peer{NodeKey: nk, DiscoKey: dk, AllowedIPs: allowed, DERP: derpURL, Endpoints: eps, Name: p.Name}, nil
}

func filterRules(rules []FilterRule, logf func(string, ...any)) []filter.Rule {
	out := make([]filter.Rule, 0, len(rules))
	for _, r := range rules {
		fr := filter.Rule{Accept: r.Action == "accept", Proto: r.Proto}
		for _, s := range r.Src {
			p, err := netip.ParsePrefix(s)
			if err != nil {
				logf("control: bad filter source %q", s)
				continue
			}
			fr.Src = append(fr.Src, p)
		}
		for _, pr := range r.Ports {
			fr.Ports = append(fr.Ports, filter.PortRange{First: pr.First, Last: pr.Last})
		}
		out = append(out, fr)
	}
	return out
}
