package derpserver

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"sync/atomic"
	"testing"
	"time"

	"uzek.local/derp/derpclient"
	"uzek.local/derp/derpproto"
	"uzek.local/derp/key"
)

// fakeControl answers verify requests: only allowed is allowed.
func fakeControl(t *testing.T, allowed key.Public, calls *atomic.Int32) *httptest.Server {
	t.Helper()
	cp := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls.Add(1)
		if r.URL.Path != "/api/v1/mesh/derp/verify" || r.Header.Get("Authorization") != "Bearer secret" {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		var req struct {
			NodeKey string `json:"node_key"`
		}
		_ = json.NewDecoder(r.Body).Decode(&req)
		_ = json.NewEncoder(w).Encode(map[string]bool{"allowed": req.NodeKey == allowed.String()})
	}))
	t.Cleanup(cp.Close)
	return cp
}

func TestControlVerifier(t *testing.T) {
	good, bad := key.NewPrivate(), key.NewPrivate()
	var calls atomic.Int32
	cp := fakeControl(t, good.Public(), &calls)
	v := &ControlVerifier{URL: cp.URL, Key: "secret"}
	_, url := newTestServer(t, Config{PrivateKey: key.NewPrivate(), Verify: v.Verify})

	dial(t, url, good)
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if c, err := derpclient.Dial(ctx, url, bad, derpclient.Options{}); err == nil {
		c.Close()
		t.Fatal("unknown node was relayed")
	}
	// The answer for the good node is cached.
	before := calls.Load()
	dial(t, url, good)
	if calls.Load() != before {
		t.Fatal("allowed answer not cached")
	}

	// A wrong verify key or an unreachable control plane refuses clients.
	wrong := &ControlVerifier{URL: cp.URL, Key: "nope"}
	if err := wrong.Verify(ctx, good.Public(), derpproto.ClientInfo{}); err == nil {
		t.Fatal("wrong verify key accepted")
	}
	down := &ControlVerifier{URL: "http://127.0.0.1:1", Key: "secret"}
	if err := down.Verify(ctx, good.Public(), derpproto.ClientInfo{}); err == nil {
		t.Fatal("unreachable control plane accepted")
	}
}

func TestReverifyDropsRefusedClients(t *testing.T) {
	node := key.NewPrivate()
	var allowed atomic.Bool
	allowed.Store(true)
	cp := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_ = json.NewEncoder(w).Encode(map[string]bool{"allowed": allowed.Load()})
	}))
	defer cp.Close()
	v := &ControlVerifier{URL: cp.URL, Key: "secret", AllowTTL: time.Millisecond, DenyTTL: time.Millisecond}
	s, url := newTestServer(t, Config{PrivateKey: key.NewPrivate(), Verify: v.Verify})
	dial(t, url, node)
	waitClients(t, s, 1)
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	go s.Reverify(ctx, 20*time.Millisecond)
	time.Sleep(100 * time.Millisecond)
	if s.ClientCount() != 1 {
		t.Fatal("allowed client dropped")
	}
	allowed.Store(false)
	waitClients(t, s, 0)
}
