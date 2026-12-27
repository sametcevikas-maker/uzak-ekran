package node

import (
	"fmt"
	"maps"
)

// Metadata returns a copy of a node's metadata, false for an unknown node.
func (r *Registry) Metadata(nodeID string) (map[string]string, bool) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return nil, false
	}
	return maps.Clone(n.Metadata), true
}

// SetOS records the operating system a node reports at its mesh login;
// enrollment does not ask for it and assumes Windows. A phone that a computer
// connects to the mesh (ADR-012) says "telefon".
func (r *Registry) SetOS(nodeID, os string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	n, ok := r.nodes[nodeID]
	if !ok || os == "" || n.OS == os {
		return
	}
	n.OS = os
	r.saveLocked(n)
}

// UpdateMetadata sets the given keys of a node's metadata; an empty value
// removes the key. It saves the node only when something changed.
func (r *Registry) UpdateMetadata(nodeID string, changes map[string]string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	n, ok := r.nodes[nodeID]
	if !ok {
		return fmt.Errorf("%w: %s", ErrNodeNotFound, nodeID)
	}
	// A new map: List hands out the node, and its readers do not hold r.mu.
	next := make(map[string]string, len(n.Metadata)+len(changes))
	maps.Copy(next, n.Metadata)
	for k, v := range changes {
		if v == "" {
			delete(next, k)
		} else {
			next[k] = v
		}
	}
	if maps.Equal(next, n.Metadata) {
		return nil
	}
	n.Metadata = next
	r.saveLocked(n)
	return nil
}
