package node

import (
	"context"
	"fmt"
	"time"
)

// Persister keeps the registry across restarts (see ADR-005). The registry
// stays the source of truth for nodes while the process runs; it writes
// through and reads once, at start. One-time enrollment keys (ADR-006) live
// only in the store.
type Persister interface {
	// LoadNodes returns every saved node.
	LoadNodes() ([]*Node, error)
	// SaveNode inserts or replaces a node (identity, names, tags, ...).
	SaveNode(n Node) error
	// SaveLastSeen stores the last-seen times of the given nodes.
	SaveLastSeen(seen map[string]time.Time) error

	// BlockNode removes the node b.NodeID and saves the block, atomically.
	BlockNode(b BlockedNode) error
	// UnblockNode removes the block on a public key and saves restored, unless
	// it is nil, atomically.
	UnblockNode(publicKey string, restored *Node) error
	// LoadBlockedNodes returns every blocked node.
	LoadBlockedNodes() ([]BlockedNode, error)

	// CreateEnrollmentKey saves a new one-time key under its hash.
	CreateEnrollmentKey(k EnrollmentKey, hash string) error
	// EnrollmentKeys lists the one-time keys, newest first.
	EnrollmentKeys() ([]EnrollmentKey, error)
	// FindEnrollmentKey looks a key up by its hash; ErrKeyNotFound when there
	// is none.
	FindEnrollmentKey(hash string) (EnrollmentKey, error)
	// RevokeEnrollmentKey revokes a key unless it was used or revoked before,
	// and returns it; ErrKeyNotFound when there is none.
	RevokeEnrollmentKey(id string, at time.Time) (EnrollmentKey, error)
	// EnrollNode marks the key used by n, saves n and lifts a block on its
	// public key, all or nothing. ErrKeyNotUsable when the key is not active.
	EnrollNode(n Node, keyHash string, now time.Time) error
}

// persister returns the store, or nil without persistent storage.
func (r *Registry) persister() Persister {
	r.mu.RLock()
	defer r.mu.RUnlock()
	return r.store
}

// DefaultLastSeenFlush is how often RunPersistence writes last-seen times.
const DefaultLastSeenFlush = time.Minute

// SetPersister turns on write-through. Call Load next, before the registry
// serves requests.
func (r *Registry) SetPersister(p Persister) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.store = p
}

// Load reads the saved nodes and blocks. The nodes start offline: an agent
// shows as online again when it connects. It returns the number of nodes
// loaded.
func (r *Registry) Load() (int, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.store == nil {
		return 0, nil
	}
	saved, err := r.store.LoadNodes()
	if err != nil {
		return 0, fmt.Errorf("loading nodes: %w", err)
	}
	for _, n := range saved {
		if n == nil || n.ID == "" || n.PublicKey == "" {
			continue
		}
		n.Online = false
		if n.Tags == nil {
			n.Tags = []string{}
		}
		if n.Endpoints == nil {
			n.Endpoints = []string{}
		}
		if n.Capabilities == nil {
			n.Capabilities = []string{}
		}
		if n.Metadata == nil {
			n.Metadata = map[string]string{}
		}
		r.nodes[n.ID] = n
		r.byPubKey[n.PublicKey] = n
	}
	blocked, err := r.store.LoadBlockedNodes()
	if err != nil {
		return 0, fmt.Errorf("loading blocked nodes: %w", err)
	}
	for _, b := range blocked {
		r.blocked[b.PublicKey] = b
	}
	return len(r.nodes), nil
}

// saveLocked writes a node through to the store. A failure is logged and the
// in-memory state stays authoritative: losing a registration because the disk
// is full would be worse than losing it on the next restart. The caller holds
// r.mu.
func (r *Registry) saveLocked(n *Node) {
	if r.store == nil {
		return
	}
	if err := r.store.SaveNode(*n); err != nil {
		r.log.Errorw("Saving node failed; it is kept in memory only", "id", n.ID, "error", err)
	}
	delete(r.seenDirty, n.ID) // SaveNode wrote last_seen too
}

// markSeenLocked notes that a node's last-seen time changed. It is written
// by FlushLastSeen, not on every heartbeat.
func (r *Registry) markSeenLocked(id string) {
	if r.store == nil {
		return
	}
	if r.seenDirty == nil {
		r.seenDirty = make(map[string]struct{})
	}
	r.seenDirty[id] = struct{}{}
}

// FlushLastSeen writes the last-seen times that changed since the last flush.
func (r *Registry) FlushLastSeen() error {
	r.mu.Lock()
	if r.store == nil || len(r.seenDirty) == 0 {
		r.mu.Unlock()
		return nil
	}
	seen := make(map[string]time.Time, len(r.seenDirty))
	for id := range r.seenDirty {
		if n, ok := r.nodes[id]; ok {
			seen[id] = n.LastSeen
		}
	}
	r.seenDirty = nil
	store := r.store
	r.mu.Unlock()

	if len(seen) == 0 {
		return nil
	}
	if err := store.SaveLastSeen(seen); err != nil {
		// Put them back so the next flush tries again.
		r.mu.Lock()
		for id := range seen {
			r.markSeenLocked(id)
		}
		r.mu.Unlock()
		return err
	}
	return nil
}

// RunPersistence flushes last-seen times every interval until ctx ends, then
// once more.
func (r *Registry) RunPersistence(ctx context.Context, interval time.Duration) {
	if interval <= 0 {
		interval = DefaultLastSeenFlush
	}
	ticker := time.NewTicker(interval)
	defer ticker.Stop()
	for {
		select {
		case <-ctx.Done():
			if err := r.FlushLastSeen(); err != nil {
				r.log.Warnw("Saving last-seen times failed", "error", err)
			}
			return
		case <-ticker.C:
			if err := r.FlushLastSeen(); err != nil {
				r.log.Warnw("Saving last-seen times failed", "error", err)
			}
		}
	}
}
