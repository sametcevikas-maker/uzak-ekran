package mesh

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/binary"
	"errors"
	"fmt"
	"net/netip"
	"slices"
	"sort"
	"sync"
	"time"

	"uzek.local/control-plane/internal/config"
)

// Errors returned to meshd; handlers map them to status codes.
var (
	ErrNodeUnknown = errors.New("node is not registered with the control plane")
	ErrNotLoggedIn = errors.New("mesh login required")
	ErrKeyInUse    = errors.New("node key is used by another node")
	ErrKeyExpired  = errors.New("node key has expired; generate a new one")
	ErrBadRequest  = errors.New("bad request")
)

// Limits on what a node may report.
const (
	MaxEndpoints   = 32
	maxHostnameLen = 255
	maxShortField  = 64
)

// NodeMeta is what the node registry knows about a node.
type NodeMeta struct {
	Name     string
	Hostname string
	Tags     []string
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
	// Lookup returns registry data for a node; false means the node was
	// deleted or never enrolled.
	Lookup func(nodeID string) (NodeMeta, bool)
	// Rules returns the current ACL.
	Rules func() []config.ACLRule
	// DERPMap returns the relay map.
	DERPMap func() *DERPMap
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
}

// Store holds the mesh state of every node. It lives in memory, like the
// node registry; after a restart nodes log in again and keep their
// addresses through RequestedAddresses.
type Store struct {
	opts Options

	mu      sync.Mutex
	alloc   *allocator
	nodes   map[string]*entry
	byKey   map[string]string // node key -> node ID
	version uint64
	changed chan struct{}
}

// NewStore creates a Store.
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
	if opts.Now == nil {
		opts.Now = time.Now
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
	return &Store{
		opts:    opts,
		alloc:   alloc,
		nodes:   make(map[string]*entry),
		byKey:   make(map[string]string),
		version: binary.LittleEndian.Uint64(b[:]) >> 16,
		changed: make(chan struct{}),
	}, nil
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
	delete(s.byKey, e.nodeKey)
	s.alloc.release(nodeID, e.v4)
	s.bumpLocked()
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

// cleanEndpoints validates reported endpoints. Addresses inside the mesh's
// own ranges are dropped: a peer must never be reached through the tunnel.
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
		if s.alloc.v4.Contains(a) || s.alloc.v6.Contains(a) || a.IsMulticast() || a.IsUnspecified() {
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
	if _, ok := s.opts.Lookup(nodeID); !ok {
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
	e, ok := s.nodes[nodeID]
	if !ok {
		v4, err := s.alloc.assign(nodeID, requested)
		if err != nil {
			return nil, err
		}
		e = &entry{nodeID: nodeID, v4: v4, v6: s.alloc.ipv6For(v4)}
		s.nodes[nodeID] = e
	}
	if e.nodeKey != req.NodeKey {
		if e.nodeKey != "" {
			delete(s.byKey, e.nodeKey)
		}
		e.nodeKey = req.NodeKey
		e.keyExpiry = now.Add(s.opts.NodeKeyExpiry)
		s.byKey[req.NodeKey] = nodeID
	} else if s.expiredLocked(e) {
		return nil, ErrKeyExpired
	}
	e.discoKey = req.DiscoKey
	e.hostname, e.os, e.version = req.Hostname, req.OS, req.Version
	e.endpoints = eps
	e.homeDERP = req.HomeDERP
	e.lastSeen = now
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
	if !ok || e.nodeKey != req.NodeKey {
		s.mu.Unlock()
		return nil, ErrNotLoggedIn
	}
	if s.expiredLocked(e) {
		s.mu.Unlock()
		return nil, ErrKeyExpired
	}
	e.lastSeen = s.opts.Now()
	if !slices.Equal(e.endpoints, eps) || e.homeDERP != req.HomeDERP {
		e.endpoints, e.homeDERP = eps, req.HomeDERP
		s.bumpLocked()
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
	if !ok || e.nodeKey != req.NodeKey {
		return nil, ErrNotLoggedIn
	}
	e.lastSeen = s.opts.Now()
	return s.netmapLocked(e), nil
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
	if _, ok := s.opts.Lookup(id); !ok {
		return VerifyResponse{}
	}
	return VerifyResponse{Allowed: true, NodeID: id}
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
		out = append(out, NodeStatus{
			NodeID:    e.nodeID,
			Name:      meta.Name,
			Hostname:  e.hostname,
			OS:        e.os,
			Version:   e.version,
			Addresses: []string{e.v4.String(), e.v6.String()},
			Endpoints: slices.Clone(e.endpoints),
			HomeDERP:  e.homeDERP,
			Online:    now.Sub(e.lastSeen) < s.opts.OnlineWindow,
			LastSeen:  e.lastSeen,
			KeyExpiry: e.keyExpiry,
			Expired:   !now.Before(e.keyExpiry),
		})
	}
	return out
}

func (e *entry) prefixes() []string {
	return []string{netip.PrefixFrom(e.v4, 32).String(), netip.PrefixFrom(e.v6, 128).String()}
}

// netmapLocked builds self's map. s.mu must be held.
func (s *Store) netmapLocked(self *entry) *NetMap {
	now := s.opts.Now()
	rules := s.opts.Rules()

	type node struct {
		e   *entry
		acl *aclNode
	}
	var all []node
	var selfACL *aclNode
	aclNodes := make([]*aclNode, 0, len(s.nodes))
	for _, e := range s.nodes {
		meta, ok := s.opts.Lookup(e.nodeID)
		if !ok {
			continue
		}
		n := &aclNode{ID: e.nodeID, Name: meta.Name, Hostname: meta.Hostname, Tags: meta.Tags, Addrs: []netip.Addr{e.v4, e.v6}}
		aclNodes = append(aclNodes, n)
		all = append(all, node{e, n})
		if e == self {
			selfACL = n
		}
	}
	if selfACL == nil {
		meta, _ := s.opts.Lookup(self.nodeID)
		selfACL = &aclNode{ID: self.nodeID, Name: meta.Name, Hostname: meta.Hostname, Tags: meta.Tags, Addrs: []netip.Addr{self.v4, self.v6}}
	}
	filter := compileFilter(rules, aclNodes, selfACL)
	sort.Slice(all, func(i, j int) bool { return all[i].e.v4.Less(all[j].e.v4) })

	nm := &NetMap{
		Version: s.version,
		Self: &SelfNode{
			NodeID:    self.nodeID,
			Name:      selfACL.Name,
			Addresses: self.prefixes(),
			NodeKey:   self.nodeKey,
			KeyExpiry: self.keyExpiry,
		},
		Peers:        []PeerNode{},
		DERPMap:      s.opts.DERPMap(),
		PacketFilter: filter,
	}
	for _, n := range all {
		e := n.e
		if e == self || !now.Before(e.keyExpiry) {
			continue
		}
		// Peers are nodes that may send to us or that we may send to.
		if !acceptsFrom(filter, n.acl.Addrs) && !acceptsFrom(compileFilter(rules, aclNodes, n.acl), selfACL.Addrs) {
			continue
		}
		nm.Peers = append(nm.Peers, PeerNode{
			NodeID:     e.nodeID,
			Name:       n.acl.Name,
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
