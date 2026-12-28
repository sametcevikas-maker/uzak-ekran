package node

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/gorilla/websocket"
	"go.uber.org/zap"
	"golang.org/x/time/rate"

	"uzek.local/control-plane/internal/companies"
	pb "uzek.local/control-plane/proto"
)

// getPubKeyPreview returns a safe preview of the public key (first 16 chars or less)
func getPubKeyPreview(pubKey interface{}) string {
	var keyStr string
	switch v := pubKey.(type) {
	case string:
		keyStr = v
	case []byte:
		keyStr = string(v)
	default:
		keyStr = fmt.Sprintf("%v", v)
	}
	if len(keyStr) > 16 {
		return keyStr[:16]
	}
	return keyStr
}

type Node struct {
	ID           string            `json:"id"`
	PublicKey    string            `json:"public_key"`
	Name         string            `json:"name"`
	Hostname     string            `json:"hostname"`
	OS           string            `json:"os"`
	Arch         string            `json:"arch"`
	Version      string            `json:"version"`
	IPv4         string            `json:"ipv4,omitempty"`
	IPv6         string            `json:"ipv6,omitempty"`
	Endpoints    []string          `json:"endpoints"`
	DERPRegion   string            `json:"derp_region"`
	Tags         []string          `json:"tags"`
	Capabilities []string          `json:"capabilities"`
	LastSeen     time.Time         `json:"last_seen"`
	RegisteredAt time.Time         `json:"registered_at"`
	Metadata     map[string]string `json:"metadata"`
	Online       bool              `json:"online"`
}

type Registry struct {
	mu       sync.RWMutex
	nodes    map[string]*Node
	byPubKey map[string]*Node
	blocked  map[string]BlockedNode // by public key (see block.go)
	log      *zap.SugaredLogger
	limiter  *rate.Limiter
	onDelete func(nodeID string)
	onTags   func(nodeID string)
	now      func() time.Time // time.Now; tests replace it

	store     Persister           // nil: memory only (see persist.go)
	companies *companies.Store    // which company each computer belongs to
	seenDirty map[string]struct{} // nodes whose last_seen changed since the last flush
	room      func(company string, has int) bool
}

// ErrTooManyNodes means that a company has as many computers as it may.
var ErrTooManyNodes = errors.New("this account has as many computers as it may: delete one in the panel first")

// SetRoom installs the check whether a company that has some computers may get
// one more. It must not call the registry.
func (r *Registry) SetRoom(fn func(company string, has int) bool) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.room = fn
}

// fullLocked reports whether a company may get no more computers. The caller
// holds r.mu.
func (r *Registry) fullLocked(company string) bool {
	if r.room == nil {
		return false
	}
	has := 0
	for _, n := range r.nodes {
		if r.companies.OfNode(n.PublicKey) == company {
			has++
		}
	}
	return !r.room(company, has)
}

// SetOnTags installs a callback run after a node's tags change.
func (r *Registry) SetOnTags(fn func(nodeID string)) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.onTags = fn
}

// ErrBadTag is returned by SetTags for an invalid tag.
var ErrBadTag = errors.New("tags must be 1-64 characters of a-z, 0-9, '-', '_' (optionally prefixed with tag:), at most 32")

// SetTags replaces a node's tags (panel users only: the mesh ACL trusts
// them).
func (r *Registry) SetTags(nodeID string, tags []string) error {
	if len(tags) > 32 {
		return ErrBadTag
	}
	clean := make([]string, 0, len(tags))
	for _, t := range tags {
		t = strings.TrimPrefix(strings.ToLower(strings.TrimSpace(t)), "tag:")
		if t == "" || len(t) > 64 || strings.Trim(t, "abcdefghijklmnopqrstuvwxyz0123456789-_") != "" {
			return ErrBadTag
		}
		if !slices.Contains(clean, t) {
			clean = append(clean, t)
		}
	}
	r.mu.Lock()
	n, ok := r.nodes[nodeID]
	if !ok {
		r.mu.Unlock()
		return fmt.Errorf("node not found: %s", nodeID)
	}
	n.Tags = clean
	r.saveLocked(n)
	onTags := r.onTags
	r.mu.Unlock()
	r.log.Infow("Node tags set", "id", nodeID, "tags", clean)
	if onTags != nil {
		onTags(nodeID)
	}
	return nil
}

// SetOnDelete installs a callback run after a node is deleted.
func (r *Registry) SetOnDelete(fn func(nodeID string)) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.onDelete = fn
}

// Tags returns a copy of a node's tags.
func (r *Registry) Tags(nodeID string) ([]string, bool) {
	_, _, tags, ok := r.Meta(nodeID)
	return tags, ok
}

// Meta returns a copy of a node's name, hostname and tags.
func (r *Registry) Meta(nodeID string) (name, hostname string, tags []string, ok bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return "", "", nil, false
	}
	return n.Name, n.Hostname, append([]string(nil), n.Tags...), true
}

// PublicKey returns the public key a node enrolled with.
func (r *Registry) PublicKey(nodeID string) (string, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return "", false
	}
	return n.PublicKey, true
}

// KeyID names the key pair of a node, for its tokens (auth.Manager.SetNodeKey).
func (r *Registry) KeyID(nodeID string) (string, bool) {
	key, ok := r.PublicKey(nodeID)
	if !ok {
		return "", false
	}
	return BlockID(key), true
}

// UseCompanies installs the saved companies. Call it before Load.
func (r *Registry) UseCompanies(c *companies.Store) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.companies = c
}

// Company returns the company a node belongs to, false for an unknown node.
func (r *Registry) Company(nodeID string) (string, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return "", false
	}
	return r.companies.OfNode(n.PublicKey), true
}

// InCompany returns the IDs of a company's nodes.
func (r *Registry) InCompany(company string) []string {
	r.mu.RLock()
	defer r.mu.RUnlock()
	ids := []string{}
	for id, n := range r.nodes {
		if r.companies.OfNode(n.PublicKey) == company {
			ids = append(ids, id)
		}
	}
	return ids
}

// Move puts a node in another company.
func (r *Registry) Move(nodeID, company, by string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return ErrNodeNotFound
	}
	if err := r.companies.PlaceNode(n.PublicKey, company, nil); err != nil {
		return err
	}
	r.log.Infow("Node moved to another company", "id", nodeID, "company", company, "by", by)
	return nil
}

func NewRegistry(log *zap.SugaredLogger) *Registry {
	return &Registry{
		nodes:     make(map[string]*Node),
		byPubKey:  make(map[string]*Node),
		blocked:   make(map[string]BlockedNode),
		companies: companies.New(),
		log:       log,
		limiter:   rate.NewLimiter(rate.Every(time.Second), 100),
		now:       time.Now,
	}
}

func (r *Registry) Register(ctx context.Context, req *pb.RegisterNodeRequest) (*Node, error) {
	if !r.limiter.Allow() {
		return nil, fmt.Errorf("rate limited")
	}

	node := &Node{
		ID:           req.NodeId,
		PublicKey:    req.PublicKey,
		Name:         req.Name,
		Hostname:     req.Hostname,
		OS:           req.Os,
		Arch:         req.Arch,
		Version:      req.Version,
		Endpoints:    req.Endpoints,
		DERPRegion:   req.DerpRegion,
		Tags:         req.Tags,
		Capabilities: req.Capabilities,
		Metadata:     req.Metadata,
		RegisteredAt: r.now(),
		LastSeen:     r.now(),
		Online:       true,
	}

	r.mu.Lock()
	defer r.mu.Unlock()

	// Same rules as RegisterSimple: an ID may not be taken over by another
	// key, and a key may not be re-registered under another ID.
	if existing, ok := r.nodes[node.ID]; ok && existing.PublicKey != node.PublicKey {
		return nil, ErrNodeIDTaken
	}
	if existing, ok := r.byPubKey[node.PublicKey]; ok {
		if existing.ID != node.ID {
			return nil, ErrPublicKeyTaken
		}
		existing.Name = node.Name
		existing.Hostname = node.Hostname
		existing.OS = node.OS
		existing.Arch = node.Arch
		existing.Version = node.Version
		existing.Endpoints = node.Endpoints
		existing.DERPRegion = node.DERPRegion
		existing.Tags = node.Tags
		existing.Capabilities = node.Capabilities
		existing.Metadata = node.Metadata
		existing.LastSeen = r.now()
		existing.Online = true
		r.saveLocked(existing)
		r.log.Infow("Node re-registered", "id", existing.ID, "pubkey", getPubKeyPreview(node.PublicKey)+"...")
		return existing, nil
	}
	if _, blocked := r.blocked[node.PublicKey]; blocked {
		return nil, ErrNodeBlocked
	}

	r.nodes[node.ID] = node
	r.byPubKey[node.PublicKey] = node
	r.saveLocked(node)
	r.log.Infow("Node registered", "id", node.ID, "name", node.Name, "pubkey", getPubKeyPreview(node.PublicKey)+"...")
	return node, nil
}

func (r *Registry) Heartbeat(ctx context.Context, nodeID string, endpoints []string) error {
	r.mu.Lock()
	defer r.mu.Unlock()

	node, ok := r.nodes[nodeID]
	if !ok {
		return fmt.Errorf("node not found: %s", nodeID)
	}

	node.Endpoints = endpoints
	node.LastSeen = r.now()
	node.Online = true
	r.markSeenLocked(nodeID)
	return nil
}

func (r *Registry) Get(nodeID string) (*Node, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	node, ok := r.nodes[nodeID]
	return node, ok
}

func (r *Registry) GetByPublicKey(pubKey string) (*Node, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	node, ok := r.byPubKey[pubKey]
	return node, ok
}

func (r *Registry) List() []*Node {
	r.mu.RLock()
	defer r.mu.RUnlock()
	nodes := make([]*Node, 0, len(r.nodes))
	for _, n := range r.nodes {
		nodes = append(nodes, n)
	}
	return nodes
}

func (r *Registry) ListOnline() []*Node {
	r.mu.RLock()
	defer r.mu.RUnlock()
	nodes := make([]*Node, 0, len(r.nodes))
	for _, n := range r.nodes {
		if n.Online && r.now().Sub(n.LastSeen) < 2*time.Minute {
			nodes = append(nodes, n)
		}
	}
	return nodes
}

// Touch marks a node as online and seen now, keeping its endpoints. Agents
// connected over the signaling WebSocket call it instead of Heartbeat.
func (r *Registry) Touch(nodeID string) {
	r.mu.Lock()
	defer r.mu.Unlock()

	if node, ok := r.nodes[nodeID]; ok {
		node.LastSeen = r.now()
		node.Online = true
		r.markSeenLocked(nodeID)
	}
}

func (r *Registry) MarkOffline(nodeID string) {
	r.mu.Lock()
	defer r.mu.Unlock()

	if node, ok := r.nodes[nodeID]; ok {
		node.Online = false
	}
}

// ErrNodeIDTaken is returned when a node ID is already registered with a
// different public key; re-registering would let a caller take it over.
var ErrNodeIDTaken = errors.New("node id already registered with a different public key")

// ErrPublicKeyTaken is returned when a public key is already registered under
// a different node ID.
var ErrPublicKeyTaken = errors.New("public key already registered under a different node id")

// newNode returns the record of a node that registers now.
func (r *Registry) newNode(nodeID, publicKey, hostname string) *Node {
	return &Node{
		ID:           nodeID,
		PublicKey:    publicKey,
		Name:         nodeID,
		Hostname:     hostname,
		OS:           "windows",
		Arch:         "amd64",
		Version:      "1.0.0",
		Endpoints:    []string{},
		DERPRegion:   "",
		Tags:         []string{},
		Capabilities: []string{},
		Metadata:     map[string]string{},
		RegisteredAt: r.now(),
		LastSeen:     r.now(),
		Online:       true,
	}
}

// admission says on what grounds enroll lets a node in. The zero value: the
// caller checked the shared enrollment key (or runs in open mode).
type admission struct {
	// known: a registered node proved its identity and no key was checked,
	// so it must still be registered.
	known bool
	// keyHash is the one-time key to use up. keyID, its ID, says which company
	// the node joins.
	keyHash, keyID string
}

// RegisterSimple registers a node without proto request
func (r *Registry) RegisterSimple(nodeID, publicKey, hostname string) (*Node, error) {
	return r.enroll(nodeID, publicKey, hostname, admission{})
}

func (r *Registry) enroll(nodeID, publicKey, hostname string, adm admission) (*Node, error) {
	node := r.newNode(nodeID, publicKey, hostname)

	r.mu.Lock()
	defer r.mu.Unlock()

	if existing, ok := r.nodes[nodeID]; ok && existing.PublicKey != publicKey {
		r.log.Warnw("Rejected registration: node id taken by another public key", "id", nodeID)
		return nil, ErrNodeIDTaken
	}

	// The same public key under the same ID is a re-registration. The same key
	// under another ID is refused: returning the existing node would hand its
	// token to whoever sent the other ID.
	if existing, ok := r.byPubKey[node.PublicKey]; ok {
		if existing.ID != nodeID {
			r.log.Warnw("Rejected registration: public key already used by another node", "id", nodeID, "existing", existing.ID)
			return nil, ErrPublicKeyTaken
		}
		existing.Hostname = node.Hostname
		existing.LastSeen = r.now()
		existing.Online = true
		r.saveLocked(existing)
		r.log.Infow("Node re-registered", "id", existing.ID, "pubkey", getPubKeyPreview(node.PublicKey)+"...")
		return existing, nil
	}

	if _, blocked := r.blocked[publicKey]; blocked && adm.keyHash == "" {
		return nil, ErrNodeBlocked
	}
	if adm.known {
		return nil, ErrNodeNotFound // deleted since the caller looked
	}
	if adm.keyHash != "" {
		if r.store == nil {
			return nil, ErrStorageRequired
		}
		// One transaction: the key is used up only if the node is saved, and
		// the node is known (and needs no key) after a restart. Its company is
		// saved first: a node must never be seen in the main company by mistake.
		company := r.companies.OfKey(adm.keyID)
		if r.fullLocked(company) {
			return nil, ErrTooManyNodes
		}
		err := r.companies.PlaceNode(publicKey, company, func() error {
			return r.store.EnrollNode(*node, adm.keyHash, r.now())
		})
		if errors.Is(err, companies.ErrNotFound) {
			return nil, ErrKeyNotUsable // the key's company was deleted
		}
		if err != nil {
			return nil, err
		}
		delete(r.blocked, publicKey)
		r.log.Infow("One-time enrollment key used", "keyID", adm.keyID, "id", nodeID)
	} else {
		r.saveLocked(node)
	}
	r.nodes[node.ID] = node
	r.byPubKey[node.PublicKey] = node
	pubkeyPreview := getPubKeyPreview(node.PublicKey)
	r.log.Infow("Node registered", "id", node.ID, "name", node.Name, "pubkey", pubkeyPreview+"...")
	return node, nil
}

// Background cleanup of stale nodes
func (r *Registry) StartCleanup(ctx context.Context, interval time.Duration) {
	ticker := time.NewTicker(interval)
	defer ticker.Stop()

	for {
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
			r.cleanupStaleNodes()
		}
	}
}

func (r *Registry) cleanupStaleNodes() {
	r.mu.Lock()
	defer r.mu.Unlock()

	cutoff := r.now().Add(-10 * time.Minute)
	for id, node := range r.nodes {
		if node.Online && node.LastSeen.Before(cutoff) {
			node.Online = false
			r.log.Infow("Node marked offline (stale)", "id", id, "last_seen", node.LastSeen)
		}
	}
}

// WebSocket upgrader
var upgrader = websocket.Upgrader{
	CheckOrigin:     func(r *http.Request) bool { return true },
	ReadBufferSize:  1024,
	WriteBufferSize: 1024,
}

type WSMessage struct {
	Type string          `json:"type"`
	Data json.RawMessage `json:"data"`
}

func mustMarshal(v any) json.RawMessage {
	data, _ := json.Marshal(v)
	return data
}
