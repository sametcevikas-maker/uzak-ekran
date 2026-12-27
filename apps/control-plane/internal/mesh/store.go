package mesh

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"sort"
	"sync"
	"time"

	"golang.org/x/time/rate"

	"uzek.local/control-plane/internal/config"
)

// Errors returned to meshd; handlers map them to status codes.
var (
	ErrNodeUnknown  = errors.New("node is not registered with the control plane")
	ErrNotLoggedIn  = errors.New("mesh login required")
	ErrKeyInUse     = errors.New("node key is used by another node")
	ErrDiscoInUse   = errors.New("disco key is used by another node")
	ErrKeyExpired   = errors.New("node key has expired; generate a new one")
	ErrBadRequest   = errors.New("bad request")
	ErrRateLimited  = errors.New("too many requests")
	ErrMeshDisabled = errors.New("mesh VPN is disabled on this control plane")
	ErrNotInMesh    = errors.New("node has not logged in to the mesh yet")
	ErrNotApproved  = errors.New("node waits for approval in the panel")
)

// Limits on what a node may report and how often.
const (
	MaxEndpoints   = 32
	maxHostnameLen = 255
	maxShortField  = 64
	// endpointBumpInterval: endpoint changes of one node wake the other
	// nodes' polls at most this often.
	endpointBumpInterval = 5 * time.Second
)

// NodeMeta is what the node registry knows about a node.
type NodeMeta struct {
	Name     string
	Hostname string
	Tags     []string
	// Company is the one the node belongs to: whatever the rules say, a node
	// has no peers in another company.
	Company string
	// Identity is the public key the node enrolled with. An approval is
	// tied to it: a node that enrolls again under the same ID with another
	// key (for example after a control plane restart emptied the registry)
	// waits for approval again.
	Identity string
}

// Options configures a Store.
type Options struct {
	IPv4Prefix netip.Prefix
	IPv6Prefix netip.Prefix
	// NodeKeyExpiry is how long a node key is valid after it was first
	// seen; meshd rotates its key before then.
	NodeKeyExpiry time.Duration
	// OnlineWindow: a node that polled within it counts as online.
	OnlineWindow time.Duration
	// StateFile keeps each node's address and keys across restarts; empty
	// keeps them in memory only.
	StateFile string
	// Lookup returns registry data for a node; false means the node was
	// deleted or never enrolled.
	Lookup func(nodeID string) (NodeMeta, bool)
	// Rules returns the current ACL.
	Rules func() []config.ACLRule
	// AutoApprove lets every enrolled node into the mesh on its first
	// login. Otherwise a panel user approves each node (Approve); until
	// then it gets its address but no peers, no packet filter entries on
	// other nodes and no DERP relay.
	AutoApprove bool
	// DERPMap returns the relay map.
	DERPMap func() *DERPMap
	// RequestRate limits each node's login and poll requests (per second;
	// burst four times as much). Zero: 5.
	RequestRate float64
	// Logf reports problems such as a state file that cannot be written.
	Logf func(format string, args ...any)
	// Now is for tests.
	Now func() time.Time
}

type entry struct {
	nodeID    string
	hostname  string
	os        string
	version   string
	nodeKey   string
	discoKey  string
	v4, v6    netip.Addr
	endpoints []string
	homeDERP  int
	keyExpiry time.Time
	lastSeen  time.Time
	// loggedIn: the node logged in since this process started (entries
	// loaded from the state file only reserve the address and keys).
	loggedIn   bool
	lastEPBump time.Time
	// approved: a panel user (or AutoApprove) let the node into the mesh,
	// while its registry identity was approvedIdentity.
	approved         bool
	approvedAt       time.Time
	approvedBy       string
	approvedIdentity string
}

// Store holds the mesh state of every node.
type Store struct {
	opts Options

	mu       sync.Mutex
	alloc    *allocator
	nodes    map[string]*entry
	byKey    map[string]string // node key -> node ID
	byDisco  map[string]string // disco key -> node ID
	version  uint64
	changed  chan struct{}
	bumpWait bool // a delayed bump is scheduled
	view     *policyView
	viewVer  uint64
	limiters map[string]*rate.Limiter
}

// NewStore creates a Store and loads StateFile if it exists.
func NewStore(opts Options) (*Store, error) {
	if !opts.IPv4Prefix.IsValid() {
		opts.IPv4Prefix = DefaultIPv4Prefix
	}
	if !opts.IPv6Prefix.IsValid() {
		opts.IPv6Prefix = DefaultIPv6Prefix
	}
	if opts.NodeKeyExpiry <= 0 {
		opts.NodeKeyExpiry = 90 * 24 * time.Hour
	}
	if opts.OnlineWindow <= 0 {
		opts.OnlineWindow = 75 * time.Second
	}
	if opts.RequestRate <= 0 {
		opts.RequestRate = 5
	}
	if opts.Now == nil {
		opts.Now = time.Now
	}
	if opts.Logf == nil {
		opts.Logf = func(string, ...any) {}
	}
	if opts.Lookup == nil || opts.Rules == nil || opts.DERPMap == nil {
		return nil, errors.New("mesh: Lookup, Rules and DERPMap are required")
	}
	alloc, err := newAllocator(opts.IPv4Prefix, opts.IPv6Prefix)
	if err != nil {
		return nil, err
	}
	// A random starting version keeps a node from mistaking a map of a
	// restarted control plane for the one it already has.
	var b [8]byte
	_, _ = rand.Read(b[:])
	s := &Store{
		opts:     opts,
		alloc:    alloc,
		nodes:    make(map[string]*entry),
		byKey:    make(map[string]string),
		byDisco:  make(map[string]string),
		version:  binary.LittleEndian.Uint64(b[:]) >> 16,
		changed:  make(chan struct{}),
		limiters: make(map[string]*rate.Limiter),
	}
	if err := s.load(); err != nil {
		return nil, err
	}
	return s, nil
}

// persisted is one node in the state file.
type persisted struct {
	NodeID           string     `json:"node_id"`
	IPv4             string     `json:"ipv4"`
	NodeKey          string     `json:"node_key"`
	DiscoKey         string     `json:"disco_key"`
	KeyExpiry        time.Time  `json:"key_expiry"`
	Approved         bool       `json:"approved,omitempty"`
	ApprovedAt       *time.Time `json:"approved_at,omitempty"`
	ApprovedBy       string     `json:"approved_by,omitempty"`
	ApprovedIdentity string     `json:"approved_identity,omitempty"`
}

func (s *Store) load() error {
	if s.opts.StateFile == "" {
		return nil
	}
	data, err := os.ReadFile(s.opts.StateFile)
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	var list []persisted
	if err := json.Unmarshal(data, &list); err != nil {
		return fmt.Errorf("mesh state %s: %w", s.opts.StateFile, err)
	}
	for _, p := range list {
		ip, err := netip.ParseAddr(p.IPv4)
		if err != nil || !s.alloc.usable(ip) {
			continue
		}
		if _, taken := s.alloc.used[ip]; taken {
			continue
		}
		s.alloc.used[ip] = p.NodeID
		e := &entry{nodeID: p.NodeID, v4: ip, v6: s.alloc.ipv6For(ip), nodeKey: p.NodeKey, discoKey: p.DiscoKey, keyExpiry: p.KeyExpiry,
			approved: p.Approved, approvedBy: p.ApprovedBy, approvedIdentity: p.ApprovedIdentity}
		if p.ApprovedAt != nil {
			e.approvedAt = *p.ApprovedAt
		}
		s.nodes[p.NodeID] = e
		if p.NodeKey != "" {
			s.byKey[p.NodeKey] = p.NodeID
		}
		if p.DiscoKey != "" {
			s.byDisco[p.DiscoKey] = p.NodeID
		}
	}
	return nil
}

// saveLocked writes the state file (atomically). A failure is logged; the
// in-memory state stays authoritative.
func (s *Store) saveLocked() {
	if err := s.writeState(); err != nil {
		s.opts.Logf("mesh: writing %s: %v", s.opts.StateFile, err)
	}
}

func (s *Store) writeState() error {
	if s.opts.StateFile == "" {
		return nil
	}
	list := make([]persisted, 0, len(s.nodes))
	for _, e := range s.nodes {
		p := persisted{NodeID: e.nodeID, IPv4: e.v4.String(), NodeKey: e.nodeKey, DiscoKey: e.discoKey, KeyExpiry: e.keyExpiry}
		if e.approved {
			at := e.approvedAt
			p.Approved, p.ApprovedAt, p.ApprovedBy, p.ApprovedIdentity = true, &at, e.approvedBy, e.approvedIdentity
		}
		list = append(list, p)
	}
	sort.Slice(list, func(i, j int) bool { return list[i].NodeID < list[j].NodeID })
	data, err := json.MarshalIndent(list, "", "  ")
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(s.opts.StateFile), 0o700); err != nil {
		return err
	}
	tmp := s.opts.StateFile + ".tmp"
	if err := os.WriteFile(tmp, data, 0o600); err != nil {
		return err
	}
	return os.Rename(tmp, s.opts.StateFile)
}

// bumpLocked publishes a change to every waiting poll.
func (s *Store) bumpLocked() {
	s.version++
	close(s.changed)
	s.changed = make(chan struct{})
}

// Changed tells the store that something outside it (the ACL, the DERP
// map, a node's tags) changed.
func (s *Store) Changed() {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.bumpLocked()
}

// Remove forgets a deleted node.
func (s *Store) Remove(nodeID string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok := s.nodes[nodeID]
	if !ok {
		return
	}
	delete(s.nodes, nodeID)
	if s.byKey[e.nodeKey] == nodeID {
		delete(s.byKey, e.nodeKey)
	}
	if s.byDisco[e.discoKey] == nodeID {
		delete(s.byDisco, e.discoKey)
	}
	delete(s.limiters, nodeID)
	s.alloc.release(nodeID, e.v4)
	s.saveLocked()
	s.bumpLocked()
}

// Allow applies the per-node request rate limit.
func (s *Store) Allow(nodeID string) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	l, ok := s.limiters[nodeID]
	if !ok {
		l = rate.NewLimiter(rate.Limit(s.opts.RequestRate), int(4*s.opts.RequestRate))
		s.limiters[nodeID] = l
	}
	return l.Allow()
}

func parseKey(s string) error {
	b, err := base64.StdEncoding.DecodeString(s)
	if err != nil || len(b) != 32 {
		return fmt.Errorf("%w: key must be 32 bytes in base64", ErrBadRequest)
	}
	var zero [32]byte
	if [32]byte(b) == zero {
		return fmt.Errorf("%w: zero key", ErrBadRequest)
	}
	return nil
}

// cleanEndpoints validates reported endpoints. Addresses peers must never
// send to are dropped: the mesh's own ranges (that would loop through the
// tunnel), loopback, link-local, multicast and unspecified addresses.
func (s *Store) cleanEndpoints(eps []string) ([]string, error) {
	if len(eps) > MaxEndpoints {
		return nil, fmt.Errorf("%w: at most %d endpoints", ErrBadRequest, MaxEndpoints)
	}
	out := make([]string, 0, len(eps))
	for _, ep := range eps {
		ap, err := netip.ParseAddrPort(ep)
		if err != nil || ap.Port() == 0 {
			return nil, fmt.Errorf("%w: bad endpoint %q", ErrBadRequest, ep)
		}
		a := ap.Addr().Unmap()
		if s.alloc.v4.Contains(a) || s.alloc.v6.Contains(a) || a.IsLoopback() || a.IsLinkLocalUnicast() ||
			a.IsMulticast() || a.IsUnspecified() || a.Zone() != "" {
			continue
		}
		out = append(out, netip.AddrPortFrom(a, ap.Port()).String())
	}
	slices.Sort(out)
	return slices.Compact(out), nil
}

func (s *Store) expiredLocked(e *entry) bool {
	return !s.opts.Now().Before(e.keyExpiry)
}

// Login records a node's keys and endpoints and returns its network map.
func (s *Store) Login(nodeID string, req LoginRequest) (*NetMap, error) {
	meta, ok := s.opts.Lookup(nodeID)
	if !ok {
		return nil, ErrNodeUnknown
	}
	if err := parseKey(req.NodeKey); err != nil {
		return nil, err
	}
	if err := parseKey(req.DiscoKey); err != nil {
		return nil, err
	}
	if len(req.Hostname) > maxHostnameLen || len(req.OS) > maxShortField || len(req.Version) > maxShortField {
		return nil, fmt.Errorf("%w: field too long", ErrBadRequest)
	}
	eps, err := s.cleanEndpoints(req.Endpoints)
	if err != nil {
		return nil, err
	}
	var requested []netip.Addr
	for _, r := range req.RequestedAddresses {
		if len(requested) == 4 {
			break
		}
		if p, ok := parsePrefixPattern(r); ok {
			requested = append(requested, p.Addr().Unmap())
		}
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	now := s.opts.Now()
	if owner, ok := s.byKey[req.NodeKey]; ok && owner != nodeID {
		return nil, ErrKeyInUse
	}
	if owner, ok := s.byDisco[req.DiscoKey]; ok && owner != nodeID {
		return nil, ErrDiscoInUse
	}
	if req.NodeKey == req.DiscoKey {
		return nil, fmt.Errorf("%w: node and disco keys must differ", ErrBadRequest)
	}
	e, ok := s.nodes[nodeID]
	identityChanged := false
	if !ok {
		// A new node may keep an address it had before (for example from
		// before a restart without a state file) if nobody holds it.
		v4, err := s.alloc.assign(nodeID, requested)
		if err != nil {
			return nil, err
		}
		e = &entry{nodeID: nodeID, v4: v4, v6: s.alloc.ipv6For(v4)}
		s.nodes[nodeID] = e
		identityChanged = true
	}
	if e.nodeKey != req.NodeKey {
		if s.byKey[e.nodeKey] == nodeID {
			delete(s.byKey, e.nodeKey)
		}
		e.nodeKey = req.NodeKey
		e.keyExpiry = now.Add(s.opts.NodeKeyExpiry)
		s.byKey[req.NodeKey] = nodeID
		identityChanged = true
	} else if s.expiredLocked(e) {
		return nil, ErrKeyExpired
	}
	if e.discoKey != req.DiscoKey {
		if s.byDisco[e.discoKey] == nodeID {
			delete(s.byDisco, e.discoKey)
		}
		e.discoKey = req.DiscoKey
		s.byDisco[req.DiscoKey] = nodeID
		identityChanged = true
	}
	e.hostname, e.os, e.version = req.Hostname, req.OS, req.Version
	e.endpoints = eps
	e.homeDERP = req.HomeDERP
	e.lastSeen = now
	e.loggedIn = true
	if s.opts.AutoApprove && !approvedFor(e, meta) {
		e.approved, e.approvedAt, e.approvedBy, e.approvedIdentity = true, now, "auto", meta.Identity
		identityChanged = true
	}
	if identityChanged {
		s.saveLocked()
	}
	s.bumpLocked()
	return s.netmapLocked(e), nil
}

// Poll reports endpoints and waits up to timeout for a map newer than
// req.Version. On timeout it returns an Unchanged map.
func (s *Store) Poll(ctx context.Context, nodeID string, req PollRequest, timeout time.Duration) (*NetMap, error) {
	if _, ok := s.opts.Lookup(nodeID); !ok {
		return nil, ErrNodeUnknown
	}
	eps, err := s.cleanEndpoints(req.Endpoints)
	if err != nil {
		return nil, err
	}

	s.mu.Lock()
	e, ok := s.nodes[nodeID]
	if !ok || !e.loggedIn || e.nodeKey != req.NodeKey {
		s.mu.Unlock()
		return nil, ErrNotLoggedIn
	}
	if s.expiredLocked(e) {
		s.mu.Unlock()
		return nil, ErrKeyExpired
	}
	now := s.opts.Now()
	e.lastSeen = now
	if !slices.Equal(e.endpoints, eps) || e.homeDERP != req.HomeDERP {
		e.endpoints, e.homeDERP = eps, req.HomeDERP
		s.endpointsChangedLocked(e, now)
	}
	if req.Version != s.version {
		nm := s.netmapLocked(e)
		s.mu.Unlock()
		return nm, nil
	}
	ch, version := s.changed, s.version
	s.mu.Unlock()

	timer := time.NewTimer(timeout)
	defer timer.Stop()
	select {
	case <-ch:
	case <-timer.C:
		return &NetMap{Version: version, Unchanged: true}, nil
	case <-ctx.Done():
		return nil, ctx.Err()
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok = s.nodes[nodeID]
	if !ok || !e.loggedIn || e.nodeKey != req.NodeKey {
		return nil, ErrNotLoggedIn
	}
	e.lastSeen = s.opts.Now()
	return s.netmapLocked(e), nil
}

// endpointsChangedLocked publishes a node's new endpoints, at most once per
// endpointBumpInterval per node; later changes are folded into one delayed
// bump.
func (s *Store) endpointsChangedLocked(e *entry, now time.Time) {
	if now.Sub(e.lastEPBump) >= endpointBumpInterval {
		e.lastEPBump = now
		s.bumpLocked()
		return
	}
	if s.bumpWait {
		return
	}
	s.bumpWait = true
	time.AfterFunc(endpointBumpInterval-now.Sub(e.lastEPBump), func() {
		s.mu.Lock()
		defer s.mu.Unlock()
		s.bumpWait = false
		s.bumpLocked()
	})
}

// Verify answers a DERP server: may this node key use the relay?
func (s *Store) Verify(nodeKey string) VerifyResponse {
	s.mu.Lock()
	id, ok := s.byKey[nodeKey]
	var e *entry
	if ok {
		e = s.nodes[id]
	}
	expired := e == nil || s.expiredLocked(e)
	s.mu.Unlock()
	if expired {
		return VerifyResponse{}
	}
	meta, ok := s.opts.Lookup(id)
	if !ok {
		return VerifyResponse{}
	}
	s.mu.Lock()
	approved := s.nodes[id] == e && approvedFor(e, meta)
	s.mu.Unlock()
	if !approved {
		return VerifyResponse{}
	}
	return VerifyResponse{Allowed: true, NodeID: id}
}

// approvedFor reports whether e may use the mesh: it was approved while
// the registry knew it under its current identity.
func approvedFor(e *entry, meta NodeMeta) bool {
	return e.approved && e.approvedIdentity == meta.Identity
}

// RequiresApproval reports whether new nodes wait for a panel user.
func (s *Store) RequiresApproval() bool { return !s.opts.AutoApprove }

// IsApproved reports whether a node may use the mesh now.
func (s *Store) IsApproved(nodeID string) bool {
	meta, ok := s.opts.Lookup(nodeID)
	if !ok {
		return false
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok := s.nodes[nodeID]
	return ok && approvedFor(e, meta)
}

// Approve lets a node into the mesh: from the next map on it gets peers
// (as the ACL allows) and other nodes see it. by names the panel user.
func (s *Store) Approve(nodeID, by string) error {
	meta, ok := s.opts.Lookup(nodeID)
	if !ok {
		return ErrNodeUnknown
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok := s.nodes[nodeID]
	if !ok {
		return ErrNotInMesh
	}
	if approvedFor(e, meta) {
		return nil
	}
	e.approved, e.approvedAt, e.approvedBy, e.approvedIdentity = true, s.opts.Now(), by, meta.Identity
	s.saveLocked()
	s.bumpLocked()
	return nil
}

// Revoke takes a node's approval back: it loses its peers and the other
// nodes drop it with their next map. It keeps its address and keys, so
// approving it again restores it.
func (s *Store) Revoke(nodeID string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok := s.nodes[nodeID]
	if !ok {
		return ErrNotInMesh
	}
	if !e.approved {
		return nil
	}
	e.approved, e.approvedAt, e.approvedBy, e.approvedIdentity = false, time.Time{}, "", ""
	s.saveLocked()
	s.bumpLocked()
	return nil
}

// NodeStatus is a node's mesh state for the management API.
type NodeStatus struct {
	NodeID    string    `json:"node_id"`
	Name      string    `json:"name"`
	Hostname  string    `json:"hostname"`
	OS        string    `json:"os"`
	Version   string    `json:"version"`
	Addresses []string  `json:"addresses"`
	Endpoints []string  `json:"endpoints"`
	HomeDERP  int       `json:"home_derp"`
	Online    bool      `json:"online"`
	LastSeen  time.Time `json:"last_seen"`
	KeyExpiry time.Time `json:"key_expiry"`
	Expired   bool      `json:"key_expired"`
	// Approved: the node may use the mesh. A node that is not approved
	// has an address but no peers.
	Approved   bool       `json:"approved"`
	ApprovedAt *time.Time `json:"approved_at,omitempty"`
	ApprovedBy string     `json:"approved_by,omitempty"`
	// IdentityChanged: the node was approved, but has since enrolled
	// again with another key, so it waits for approval again.
	IdentityChanged bool `json:"identity_changed,omitempty"`
}

// List returns every node's mesh state, sorted by address.
func (s *Store) List() []NodeStatus {
	s.mu.Lock()
	entries := make([]entry, 0, len(s.nodes))
	for _, e := range s.nodes {
		entries = append(entries, *e)
	}
	s.mu.Unlock()
	sort.Slice(entries, func(i, j int) bool { return entries[i].v4.Less(entries[j].v4) })
	now := s.opts.Now()
	out := make([]NodeStatus, 0, len(entries))
	for _, e := range entries {
		meta, _ := s.opts.Lookup(e.nodeID)
		approved := approvedFor(&e, meta)
		var approvedAt *time.Time
		if approved {
			at := e.approvedAt
			approvedAt = &at
		}
		out = append(out, NodeStatus{
			NodeID:    e.nodeID,
			Name:      meta.Name,
			Hostname:  e.hostname,
			OS:        e.os,
			Version:   e.version,
			Addresses: []string{e.v4.String(), e.v6.String()},
			Endpoints: slices.Clone(e.endpoints),
			HomeDERP:  e.homeDERP,
			Online:    e.loggedIn && now.Sub(e.lastSeen) < s.opts.OnlineWindow,
			LastSeen:  e.lastSeen,
			KeyExpiry: e.keyExpiry,
			Expired:   !now.Before(e.keyExpiry),

			Approved:        approved,
			ApprovedAt:      approvedAt,
			ApprovedBy:      map[bool]string{true: e.approvedBy}[approved],
			IdentityChanged: e.approved && !approved,
		})
	}
	return out
}

func (e *entry) prefixes() []string {
	return []string{netip.PrefixFrom(e.v4, 32).String(), netip.PrefixFrom(e.v6, 128).String()}
}

// peerEntries returns the entries that can be peers (logged in, known to
// the registry, approved) with their ACL view, sorted by address.
func (s *Store) peerEntries() ([]*entry, []*aclNode) {
	es := make([]*entry, 0, len(s.nodes))
	for _, e := range s.nodes {
		if e.loggedIn {
			es = append(es, e)
		}
	}
	sort.Slice(es, func(i, j int) bool { return es[i].v4.Less(es[j].v4) })
	var keep []*entry
	var nodes []*aclNode
	for _, e := range es {
		meta, ok := s.opts.Lookup(e.nodeID)
		if !ok || !approvedFor(e, meta) {
			continue
		}
		keep = append(keep, e)
		nodes = append(nodes, &aclNode{ID: e.nodeID, Name: meta.Name, Hostname: meta.Hostname, Tags: meta.Tags, Company: meta.Company, Addrs: []netip.Addr{e.v4, e.v6}})
	}
	return keep, nodes
}

// viewLocked returns the ACL evaluated for the current version.
func (s *Store) viewLocked() *policyView {
	if s.view == nil || s.viewVer != s.version {
		_, nodes := s.peerEntries()
		s.view = compilePolicy(s.opts.Rules(), nodes)
		s.viewVer = s.version
	}
	return s.view
}

// netmapLocked builds self's map. s.mu must be held.
func (s *Store) netmapLocked(self *entry) *NetMap {
	now := s.opts.Now()
	view := s.viewLocked()
	meta, _ := s.opts.Lookup(self.nodeID)
	filter := view.filters[self.nodeID]
	if filter == nil {
		filter = []FilterRule{}
	}
	nm := &NetMap{
		Version: s.version,
		Self: &SelfNode{
			NodeID:    self.nodeID,
			Name:      meta.Name,
			Addresses: self.prefixes(),
			NodeKey:   self.nodeKey,
			KeyExpiry: self.keyExpiry,
		},
		Peers:        []PeerNode{},
		DERPMap:      s.opts.DERPMap(),
		PacketFilter: filter,
	}
	if !approvedFor(self, meta) {
		// Waiting for a panel user: no peers, nothing let in.
		nm.Self.PendingApproval = true
		nm.PacketFilter = []FilterRule{}
		return nm
	}
	entries, nodes := s.peerEntries()
	for i, e := range entries {
		if e == self || !now.Before(e.keyExpiry) || !view.related(self.nodeID, e.nodeID) {
			continue
		}
		nm.Peers = append(nm.Peers, PeerNode{
			NodeID:     e.nodeID,
			Name:       nodes[i].Name,
			NodeKey:    e.nodeKey,
			DiscoKey:   e.discoKey,
			Addresses:  e.prefixes(),
			AllowedIPs: e.prefixes(),
			Endpoints:  slices.Clone(e.endpoints),
			HomeDERP:   e.homeDERP,
			Online:     now.Sub(e.lastSeen) < s.opts.OnlineWindow,
			LastSeen:   e.lastSeen,
			KeyExpiry:  e.keyExpiry,
		})
	}
	return nm
}
