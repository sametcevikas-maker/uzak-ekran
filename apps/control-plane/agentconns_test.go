package main

import (
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

// After a restart the control plane saw an agent's good connection first and
// then an older one, delivered late by Docker's proxy, that closed at once.
// The agent must stay reachable over the good one.
func TestLateConnectionDoesNotHideTheGoodOne(t *testing.T) {
	conns := newAgentConns()
	good, agent := legacyPair(t)
	late, _ := legacyPair(t)

	conns.add("pc", good)
	conns.add("pc", late)
	if !conns.remove("pc", late) {
		t.Fatal("the agent counts as disconnected while its good connection is open")
	}
	ws := conns.get("pc")
	if ws != good {
		t.Fatalf("messages go to %p, want the good connection %p", ws, good)
	}
	if err := ws.WriteMessage(websocket.TextMessage, []byte("offer")); err != nil {
		t.Fatal(err)
	}
	agent.SetReadDeadline(time.Now().Add(5 * time.Second))
	if _, msg, err := agent.ReadMessage(); err != nil || string(msg) != "offer" {
		t.Fatalf("agent got %q, %v", msg, err)
	}

	if conns.remove("pc", good) {
		t.Fatal("still connected after the last connection closed")
	}
	if conns.get("pc") != nil {
		t.Fatal("a closed connection is still in use")
	}
}

func TestReconnectReplacesTheOldConnection(t *testing.T) {
	conns := newAgentConns()
	old, _ := legacyPair(t)
	fresh, _ := legacyPair(t)
	conns.add("pc", old)
	conns.add("pc", fresh)
	if conns.get("pc") != fresh {
		t.Fatal("messages still go to the old connection")
	}
	// The old one is noticed as dead later.
	if !conns.remove("pc", old) || conns.get("pc") != fresh {
		t.Fatal("closing the old connection touched the new one")
	}
	if conns.remove("other", old) || conns.get("other") != nil {
		t.Fatal("unknown node has a connection")
	}
}

// A computer deleted in the panel must lose all its connections, not only the
// one in use.
func TestCloseAllClosesEveryConnectionOfTheNode(t *testing.T) {
	conns := newAgentConns()
	first, agent1 := legacyPair(t)
	second, agent2 := legacyPair(t)
	other, _ := legacyPair(t)
	conns.add("pc", first)
	conns.add("pc", second)
	conns.add("other", other)

	conns.closeAll("pc")
	for i, agent := range []*websocket.Conn{agent1, agent2} {
		agent.SetReadDeadline(time.Now().Add(5 * time.Second))
		if _, _, err := agent.ReadMessage(); err == nil || isTimeout(err) {
			t.Errorf("connection %d is still open: %v", i+1, err)
		}
	}
	if err := other.WriteMessage(websocket.TextMessage, []byte("x")); err != nil {
		t.Errorf("another node's connection was closed: %v", err)
	}
}

func isTimeout(err error) bool {
	t, ok := err.(interface{ Timeout() bool })
	return ok && t.Timeout()
}
