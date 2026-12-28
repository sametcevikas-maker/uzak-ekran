package node

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"slices"
	"strings"
	"time"
)

// BlockedNode is a computer that was deleted in the panel. Its agent still
// has its key pair, and perhaps the shared enrollment key, so without this
// record it would enroll itself again the next time it starts.
//
// The block is on the public key, not on the node ID: a reinstalled computer
// has a new key pair and may take the old name.
type BlockedNode struct {
	ID        string    `json:"id"` // names the public key in URLs
	PublicKey string    `json:"-"`
	NodeID    string    `json:"node_id"`
	Hostname  string    `json:"hostname"`
	BlockedBy string    `json:"blocked_by"`
	BlockedAt time.Time `json:"blocked_at"`
}

// BlockID is the BlockedNode.ID of a public key.
func BlockID(publicKey string) string {
	sum := sha256.Sum256([]byte(publicKey))
	return hex.EncodeToString(sum[:8])
}

var (
	// ErrNodeBlocked: the node was deleted in the panel.
	ErrNodeBlocked = errors.New("this computer was removed in the panel; unblock it there, or enroll it with a new one-time key")
	// ErrNodeNotFound: no such node.
	ErrNodeNotFound = errors.New("node not found")
)

// Delete removes a node and blocks its public key. When the block cannot be
// saved nothing changes and the error is returned: the panel must not show a
// computer as removed that a restart would let back in.
func (r *Registry) Delete(nodeID, by string) error {
	r.mu.Lock()
	node, ok := r.nodes[nodeID]
	if !ok {
		r.mu.Unlock()
		return ErrNodeNotFound
	}
	b := BlockedNode{
		ID: BlockID(node.PublicKey), PublicKey: node.PublicKey, NodeID: nodeID,
		Hostname: node.Hostname, BlockedBy: by, BlockedAt: r.now(),
	}
	if r.store != nil {
		if err := r.store.BlockNode(b); err != nil {
			r.mu.Unlock()
			return err
		}
	}
	r.blocked[b.PublicKey] = b
	delete(r.nodes, nodeID)
	delete(r.byPubKey, node.PublicKey)
	delete(r.seenDirty, nodeID)
	onDelete := r.onDelete
	r.mu.Unlock()
	r.log.Infow("Node deleted and blocked", "id", nodeID, "by", by)
	if onDelete != nil {
		onDelete(nodeID)
	}
	return nil
}

// Blocked reports whether a public key was deleted in the panel.
func (r *Registry) Blocked(publicKey string) bool {
	r.mu.RLock()
	defer r.mu.RUnlock()
	_, ok := r.blocked[publicKey]
	return ok
}

// BlockedNodes lists the blocked computers, latest first.
func (r *Registry) BlockedNodes() []BlockedNode {
	r.mu.RLock()
	defer r.mu.RUnlock()
	out := make([]BlockedNode, 0, len(r.blocked))
	for _, b := range r.blocked {
		out = append(out, b)
	}
	slices.SortFunc(out, func(a, b BlockedNode) int {
		if c := b.BlockedAt.Compare(a.BlockedAt); c != 0 {
			return c
		}
		return strings.Compare(a.ID, b.ID)
	})
	return out
}

// blockedCompany returns the company of a blocked computer (BlockedNode.ID).
func (r *Registry) blockedCompany(id string) (string, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	for key, b := range r.blocked {
		if b.ID == id {
			return r.companies.OfNode(key), true
		}
	}
	return "", false
}

// Unblock lets a blocked computer (BlockedNode.ID) back in: it is registered
// again under its old node ID and key, so its agent returns with its
// signature alone, whatever enrollment key it still has. Tags and the mesh
// approval are not restored. If another key took the node ID meanwhile (a
// reinstalled computer), only the block is lifted. ErrTooManyNodes: the
// company has no room for it.
func (r *Registry) Unblock(id, by string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	for key, b := range r.blocked {
		if b.ID != id {
			continue
		}
		var restored *Node
		if _, taken := r.nodes[b.NodeID]; !taken {
			if r.fullLocked(r.companies.OfNode(key)) {
				return ErrTooManyNodes
			}
			restored = r.newNode(b.NodeID, key, b.Hostname)
			restored.Online = false
			restored.LastSeen = b.BlockedAt
		}
		if r.store != nil {
			if err := r.store.UnblockNode(key, restored); err != nil {
				return err
			}
		}
		delete(r.blocked, key)
		if restored != nil {
			r.nodes[restored.ID] = restored
			r.byPubKey[key] = restored
		}
		r.log.Infow("Node unblocked", "id", b.NodeID, "by", by, "restored", restored != nil)
		return nil
	}
	return ErrNodeNotFound
}
