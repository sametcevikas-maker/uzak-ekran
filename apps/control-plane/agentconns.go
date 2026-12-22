package main

import (
	"slices"
	"sync"
)

// agentConns holds the open signaling WebSockets of every agent.
//
// An agent uses one connection, but the server can see several at once, and
// not in the order the agent made them: while the control plane restarts, a
// proxy in front of it (Docker's) may accept a connection the agent soon gives
// up on, and deliver it after the agent's next, good one. So the newest
// connection is only a guess. When it closes, the one before it takes over;
// forgetting the agent instead left it listed as online but unreachable.
type agentConns struct {
	mu     sync.RWMutex
	byNode map[string][]*legacyConn // oldest first, never empty
}

func newAgentConns() *agentConns {
	return &agentConns{byNode: make(map[string][]*legacyConn)}
}

// add makes ws the connection messages for nodeID go to.
func (a *agentConns) add(nodeID string, ws *legacyConn) {
	a.mu.Lock()
	defer a.mu.Unlock()
	a.byNode[nodeID] = append(a.byNode[nodeID], ws)
}

// remove forgets a closed connection and reports whether nodeID has another
// one open.
func (a *agentConns) remove(nodeID string, ws *legacyConn) bool {
	a.mu.Lock()
	defer a.mu.Unlock()
	conns := slices.DeleteFunc(a.byNode[nodeID], func(c *legacyConn) bool { return c == ws })
	if len(conns) == 0 {
		delete(a.byNode, nodeID)
		return false
	}
	a.byNode[nodeID] = conns
	return true
}

// get returns the connection to nodeID, or nil when it has none.
func (a *agentConns) get(nodeID string) *legacyConn {
	a.mu.RLock()
	defer a.mu.RUnlock()
	conns := a.byNode[nodeID]
	if len(conns) == 0 {
		return nil
	}
	return conns[len(conns)-1]
}

// closeAll closes every connection of nodeID. Their read loops then remove
// them.
func (a *agentConns) closeAll(nodeID string) {
	a.mu.RLock()
	conns := slices.Clone(a.byNode[nodeID])
	a.mu.RUnlock()
	for _, ws := range conns {
		ws.Close()
	}
}
