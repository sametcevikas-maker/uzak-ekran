package control

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"sync"
	"testing"
	"time"

	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
)

type staticToken string

func (s staticToken) Token(context.Context) (string, error) { return string(s), nil }
func (staticToken) Invalidate()                             {}

// fakeControl refuses the first login with key_expired, then serves a map
// with one peer; polls time out quickly.
type fakeControl struct {
	mu       sync.Mutex
	disabled bool // polls answer 403 mesh_disabled
	// pending: logins and polls answer "waiting for approval"; once it is
	// cleared a poll returns the full map as version 8.
	pending    bool
	hadPending bool
	logins     []LoginRequest
	polls      int
	peerNode   key.Public
	peerDisco  key.Public
}

func (f *fakeControl) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	if r.Header.Get("Authorization") != "Bearer tok" {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	w.Header().Set("Content-Type", "application/json")
	switch r.URL.Path {
	case "/api/v1/mesh/login":
		var req LoginRequest
		_ = json.NewDecoder(r.Body).Decode(&req)
		f.logins = append(f.logins, req)
		if len(f.logins) == 1 {
			w.WriteHeader(http.StatusConflict)
			json.NewEncoder(w).Encode(map[string]string{"error": "expired", "code": "key_expired"})
			return
		}
		json.NewEncoder(w).Encode(f.netmap(req.NodeKey, 7))
	case "/api/v1/mesh/poll":
		var req PollRequest
		_ = json.NewDecoder(r.Body).Decode(&req)
		f.polls++
		if f.disabled {
			w.WriteHeader(http.StatusForbidden)
			json.NewEncoder(w).Encode(map[string]string{"error": "mesh disabled", "code": "mesh_disabled"})
			return
		}
		time.Sleep(20 * time.Millisecond)
		if f.hadPending && !f.pending && req.Version == 7 {
			json.NewEncoder(w).Encode(f.netmap(req.NodeKey, 8))
			return
		}
		json.NewEncoder(w).Encode(NetMap{Version: req.Version, Unchanged: true})
	default:
		w.WriteHeader(http.StatusNotFound)
	}
}

func (f *fakeControl) netmap(nodeKey string, version uint64) NetMap {
	self := &SelfNode{NodeID: "n1", Name: "n1", Addresses: []string{"100.64.0.1/32"}, NodeKey: nodeKey, KeyExpiry: time.Now().Add(time.Hour)}
	derpMap := &DERPMap{HomeRegion: 1, Regions: []DERPRegion{{RegionID: 1, Nodes: []DERPNode{{URL: "ws://127.0.0.1:1/derp"}}}}}
	if f.pending {
		f.hadPending = true
		self.PendingApproval = true
		return NetMap{Version: version, Self: self, Peers: []PeerNode{}, DERPMap: derpMap, PacketFilter: []FilterRule{}}
	}
	return NetMap{
		Version: version,
		Self:    self,
		Peers: []PeerNode{{
			NodeID: "n2", Name: "n2", NodeKey: f.peerNode.String(), DiscoKey: f.peerDisco.String(),
			Addresses: []string{"100.64.0.2/32"}, AllowedIPs: []string{"100.64.0.2/32"}, HomeDERP: 1,
		}},
		DERPMap:      derpMap,
		PacketFilter: []FilterRule{{Action: "accept", Src: []string{"100.64.0.2/32"}, Proto: "icmp"}},
	}
}

func TestNodeWaitsForApproval(t *testing.T) {
	fc := &fakeControl{peerNode: key.NewPrivate().Public(), peerDisco: key.NewPrivate().Public(), pending: true}
	srv := httptest.NewServer(fc)
	defer srv.Close()

	var mu sync.Mutex
	started := 0
	n := New(Options{
		Client:      &Client{BaseURL: srv.URL, Tokens: staticToken("tok")},
		NodeKey:     key.NewPrivate(),
		DiscoKey:    key.NewPrivate(),
		SaveNodeKey: func(key.Private) error { return nil },
		StateDir:    t.TempDir(),
		NewEngine: func(c engine.Config) (*engine.Engine, error) {
			e, _, err := engine.NewNetstack(c)
			mu.Lock()
			started++
			mu.Unlock()
			return e, err
		},
	})
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- n.Run(ctx) }()
	defer func() { cancel(); <-done }()

	deadline := time.Now().Add(10 * time.Second)
	for !n.State().PendingApproval {
		if time.Now().After(deadline) {
			t.Fatalf("never pending: %+v", n.State())
		}
		time.Sleep(20 * time.Millisecond)
	}
	time.Sleep(200 * time.Millisecond)
	mu.Lock()
	if started != 0 {
		t.Fatalf("engine started %d times while waiting for approval", started)
	}
	mu.Unlock()
	if st := n.State(); !st.Connected || st.NodeID != "n1" || st.Peers != 0 {
		t.Fatalf("pending state: %+v", st)
	}

	fc.mu.Lock()
	fc.pending = false
	fc.mu.Unlock()
	for st := n.State(); st.PendingApproval || st.Peers != 1; st = n.State() {
		if time.Now().After(deadline) {
			t.Fatalf("approval not applied: %+v", st)
		}
		time.Sleep(20 * time.Millisecond)
	}
	mu.Lock()
	defer mu.Unlock()
	if started != 1 {
		t.Fatalf("engine started %d times", started)
	}
}

func TestNodeRotatesExpiredKeyAndAppliesMap(t *testing.T) {
	fc := &fakeControl{peerNode: key.NewPrivate().Public(), peerDisco: key.NewPrivate().Public()}
	srv := httptest.NewServer(fc)
	defer srv.Close()

	first := key.NewPrivate()
	var saved []key.Private
	var engines []*engine.Engine
	var mu sync.Mutex
	n := New(Options{
		Client:      &Client{BaseURL: srv.URL, Tokens: staticToken("tok")},
		NodeKey:     first,
		DiscoKey:    key.NewPrivate(),
		SaveNodeKey: func(k key.Private) error { mu.Lock(); saved = append(saved, k); mu.Unlock(); return nil },
		StateDir:    t.TempDir(),
		Hostname:    "test",
		NewEngine: func(c engine.Config) (*engine.Engine, error) {
			e, _, err := engine.NewNetstack(c)
			if err == nil {
				mu.Lock()
				engines = append(engines, e)
				mu.Unlock()
			}
			return e, err
		},
	})
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- n.Run(ctx) }()

	// The login already carries the map, so wait for the first poll too: cancelling as
	// soon as the map is applied could beat the poll under load ("never polled" in CI).
	polled := func() bool { fc.mu.Lock(); defer fc.mu.Unlock(); return fc.polls > 0 }
	deadline := time.Now().Add(10 * time.Second)
	for n.State().Peers != 1 || !n.State().Connected || !polled() {
		if time.Now().After(deadline) {
			t.Fatalf("map not applied or never polled: %+v", n.State())
		}
		time.Sleep(20 * time.Millisecond)
	}
	cancel()
	<-done

	fc.mu.Lock()
	defer fc.mu.Unlock()
	mu.Lock()
	defer mu.Unlock()
	if len(saved) != 1 || len(fc.logins) < 2 {
		t.Fatalf("saved %d keys, %d logins", len(saved), len(fc.logins))
	}
	if fc.logins[0].NodeKey != first.Public().String() || fc.logins[1].NodeKey != saved[0].Public().String() {
		t.Fatal("second login did not use the rotated key")
	}
	if len(engines) != 1 || engines[0].NodeKey() != saved[0].Public() {
		t.Fatal("engine not started with the rotated key")
	}
	st := engines[0].Status()
	if len(st.Peers) != 1 || st.Peers[0].NodeKey != fc.peerNode || st.Peers[0].DERP != "ws://127.0.0.1:1/derp" {
		t.Fatalf("engine peers: %+v", st.Peers)
	}
	if fc.polls == 0 {
		t.Fatal("never polled")
	}
}

func TestNodeLeavesMeshWhenDisabled(t *testing.T) {
	fc := &fakeControl{peerNode: key.NewPrivate().Public(), peerDisco: key.NewPrivate().Public()}
	srv := httptest.NewServer(fc)
	defer srv.Close()
	old := MeshDisabledRetry
	MeshDisabledRetry = time.Hour
	defer func() { MeshDisabledRetry = old }()

	var mu sync.Mutex
	var live *engine.Engine
	n := New(Options{
		Client:   &Client{BaseURL: srv.URL, Tokens: staticToken("tok")},
		NodeKey:  key.NewPrivate(),
		DiscoKey: key.NewPrivate(),
		StateDir: t.TempDir(),
		NewEngine: func(c engine.Config) (*engine.Engine, error) {
			e, _, err := engine.NewNetstack(c)
			mu.Lock()
			live = e
			mu.Unlock()
			return e, err
		},
		OnEngine: func(e *engine.Engine) {
			if e == nil {
				mu.Lock()
				live = nil
				mu.Unlock()
			}
		},
		SaveNodeKey: func(key.Private) error { return nil },
	})
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan error, 1)
	go func() { done <- n.Run(ctx) }()

	deadline := time.Now().Add(10 * time.Second)
	for !n.State().Connected {
		if time.Now().After(deadline) {
			t.Fatalf("never connected: %+v", n.State())
		}
		time.Sleep(20 * time.Millisecond)
	}
	fc.mu.Lock()
	fc.disabled = true
	fc.mu.Unlock()
	for {
		mu.Lock()
		gone := live == nil
		mu.Unlock()
		if gone && !n.State().Connected {
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("engine still up after mesh_disabled: %+v", n.State())
		}
		time.Sleep(20 * time.Millisecond)
	}
	fc.mu.Lock()
	polls := fc.polls
	fc.mu.Unlock()
	time.Sleep(200 * time.Millisecond)
	fc.mu.Lock()
	defer fc.mu.Unlock()
	if fc.polls != polls || len(fc.logins) > 3 {
		t.Fatalf("kept asking a control plane with the mesh off (%d polls, %d logins)", fc.polls, len(fc.logins))
	}
	cancel()
	<-done
}

func TestResolveDERP(t *testing.T) {
	pin := key.NewPrivate().Public()
	m := &DERPMap{
		HomeRegion:  1,
		STUNServers: []string{"stun.example:3478"},
		Regions: []DERPRegion{
			{RegionID: 1, Nodes: []DERPNode{{URL: "wss://a/derp", STUN: "a:3478", Insecure: true}}},
			{RegionID: 2, Nodes: []DERPNode{{URL: "wss://b/derp", PublicKey: pin.String()}}},
		},
	}
	n := New(Options{})
	v := n.resolveDERP(m)
	if v.home != "wss://a/derp" || v.homeRegion != 1 || !v.insecure || v.keys["wss://b/derp"] != pin {
		t.Fatalf("%+v", v)
	}
	n = New(Options{DERPURL: "wss://b/derp"})
	v = n.resolveDERP(m)
	if v.home != "wss://b/derp" || v.homeRegion != 2 || v.insecure {
		t.Fatalf("override: %+v", v)
	}
	p, err := toEnginePeer(PeerNode{NodeKey: pin.String(), DiscoKey: pin.String(), AllowedIPs: []string{"100.64.0.5/32"}, HomeDERP: 1}, v)
	if err != nil || p.DERP != "wss://a/derp" {
		t.Fatalf("peer on another relay: %+v %v", p, err)
	}
}
