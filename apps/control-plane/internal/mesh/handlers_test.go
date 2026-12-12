package mesh

import (
	"bytes"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
)

type testEnv struct {
	t      *testing.T
	srv    *httptest.Server
	store  *Store
	auth   *auth.Manager
	mu     sync.Mutex
	nodes  map[string]NodeMeta
	rules  []config.ACLRule
	now    time.Time
	verify string
}

func newTestEnv(t *testing.T) *testEnv { return newTestEnvWith(t, "", "") }

func newTestEnvWith(t *testing.T, stateFile, disabled string) *testEnv {
	t.Helper()
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	env := &testEnv{t: t, nodes: map[string]NodeMeta{}, now: time.Now(), verify: "derp-verify-key-for-tests"}
	env.auth = auth.NewManager(config.AuthConfig{
		JWTSecret: "0123456789abcdef0123456789abcdef-test", TokenExpiry: time.Hour, RefreshExpiry: time.Hour, Issuer: "test",
	}, log)
	store, err := NewStore(Options{
		NodeKeyExpiry: 24 * time.Hour,
		StateFile:     stateFile,
		RequestRate:   50,
		Lookup: func(id string) (NodeMeta, bool) {
			env.mu.Lock()
			defer env.mu.Unlock()
			m, ok := env.nodes[id]
			return m, ok
		},
		Rules: func() []config.ACLRule {
			env.mu.Lock()
			defer env.mu.Unlock()
			return env.rules
		},
		DERPMap: func() *DERPMap {
			return DERPMapFromConfig(config.DERPConfig{DefaultRegion: "fra", Regions: []config.DERPRegion{{
				RegionID: 1, RegionCode: "fra", Nodes: []config.DERPNode{{Name: "fra-1", HostName: "derp.test"}},
			}}})
		},
		Now: func() time.Time {
			env.mu.Lock()
			defer env.mu.Unlock()
			return env.now
		},
	})
	if err != nil {
		t.Fatal(err)
	}
	env.store = store
	r := gin.New()
	RegisterRoutes(r.Group("/api/v1"), HandlerOptions{
		Store: store, AuthMgr: env.auth, Log: log, PollTimeout: 300 * time.Millisecond, DERPVerifyKey: env.verify, Disabled: disabled,
	})
	env.srv = httptest.NewServer(r)
	t.Cleanup(env.srv.Close)
	return env
}

func (e *testEnv) addNode(id string, tags ...string) string {
	e.mu.Lock()
	e.nodes[id] = NodeMeta{Name: id, Hostname: id + "-host", Tags: tags}
	e.mu.Unlock()
	tok, _, err := e.auth.GenerateToken(id)
	if err != nil {
		e.t.Fatal(err)
	}
	return tok
}

func newKey() string {
	var b [32]byte
	_, _ = rand.Read(b[:])
	return base64.StdEncoding.EncodeToString(b[:])
}

func (e *testEnv) post(path, token string, body any, out any) (int, string) {
	e.t.Helper()
	b, _ := json.Marshal(body)
	req, _ := http.NewRequest("POST", e.srv.URL+path, bytes.NewReader(b))
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		e.t.Fatal(err)
	}
	defer resp.Body.Close()
	var raw json.RawMessage
	_ = json.NewDecoder(resp.Body).Decode(&raw)
	var code struct {
		Code string `json:"code"`
	}
	_ = json.Unmarshal(raw, &code)
	if out != nil && resp.StatusCode == http.StatusOK {
		if err := json.Unmarshal(raw, out); err != nil {
			e.t.Fatal(err)
		}
	}
	return resp.StatusCode, code.Code
}

func (e *testEnv) login(token, nodeKey string, extra func(*LoginRequest)) *NetMap {
	e.t.Helper()
	req := LoginRequest{NodeKey: nodeKey, DiscoKey: newKey(), Hostname: "h", OS: "linux", Endpoints: []string{"192.0.2.1:41641"}, HomeDERP: 1}
	if extra != nil {
		extra(&req)
	}
	var nm NetMap
	if st, code := e.post("/api/v1/mesh/login", token, req, &nm); st != http.StatusOK {
		e.t.Fatalf("login: %d %s", st, code)
	}
	return &nm
}

func TestLoginAndPeers(t *testing.T) {
	env := newTestEnv(t)
	ta, tb := env.addNode("a"), env.addNode("b")
	ka, kb := newKey(), newKey()
	nmA := env.login(ta, ka, nil)
	if nmA.Self.Addresses[0] != "100.64.0.1/32" || nmA.Self.Addresses[1] != "fd7a:7a6b:6d73::6440:1/128" {
		t.Fatalf("self: %+v", nmA.Self)
	}
	if len(nmA.Peers) != 0 || nmA.DERPMap.HomeRegion != 1 || nmA.DERPMap.Regions[0].Nodes[0].URL != "wss://derp.test/derp" {
		t.Fatalf("map: %+v", nmA)
	}
	nmB := env.login(tb, kb, func(r *LoginRequest) {
		// Mesh addresses are never endpoints.
		r.Endpoints = append(r.Endpoints, "100.64.0.9:41641")
	})
	if len(nmB.Peers) != 1 || nmB.Peers[0].NodeKey != ka {
		t.Fatalf("b peers: %+v", nmB.Peers)
	}

	// A's poll with its old version returns at once with B.
	var nm NetMap
	if st, _ := env.post("/api/v1/mesh/poll", ta, PollRequest{Version: nmA.Version, NodeKey: ka, Endpoints: []string{"192.0.2.1:41641"}, HomeDERP: 1}, &nm); st != 200 {
		t.Fatal(st)
	}
	if len(nm.Peers) != 1 || nm.Peers[0].NodeKey != kb || len(nm.Peers[0].Endpoints) != 1 || nm.Peers[0].AllowedIPs[0] != "100.64.0.2/32" {
		t.Fatalf("a poll: %+v", nm)
	}

	// An unchanged poll times out.
	var nm2 NetMap
	env.post("/api/v1/mesh/poll", ta, PollRequest{Version: nm.Version, NodeKey: ka, Endpoints: []string{"192.0.2.1:41641"}, HomeDERP: 1}, &nm2)
	if !nm2.Unchanged || nm2.Version != nm.Version {
		t.Fatalf("expected unchanged: %+v", nm2)
	}

	// A waiting poll wakes up when B changes its endpoints.
	done := make(chan NetMap, 1)
	go func() {
		var nm3 NetMap
		env.post("/api/v1/mesh/poll", ta, PollRequest{Version: nm.Version, NodeKey: ka, Endpoints: []string{"192.0.2.1:41641"}, HomeDERP: 1}, &nm3)
		done <- nm3
	}()
	time.Sleep(50 * time.Millisecond)
	env.post("/api/v1/mesh/poll", tb, PollRequest{Version: 0, NodeKey: kb, Endpoints: []string{"198.51.100.7:5000"}, HomeDERP: 1}, nil)
	select {
	case nm3 := <-done:
		if nm3.Unchanged || nm3.Peers[0].Endpoints[0] != "198.51.100.7:5000" {
			t.Fatalf("woken poll: %+v", nm3)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("poll did not wake up")
	}
}

func TestLoginErrors(t *testing.T) {
	env := newTestEnv(t)
	ta, tb := env.addNode("a"), env.addNode("b")
	ka := newKey()
	env.login(ta, ka, nil)

	// Another node cannot claim A's key.
	if st, code := env.post("/api/v1/mesh/login", tb, LoginRequest{NodeKey: ka, DiscoKey: newKey()}, nil); st != 409 || code != "key_in_use" {
		t.Fatalf("key reuse: %d %s", st, code)
	}
	// Bad keys.
	if st, _ := env.post("/api/v1/mesh/login", tb, LoginRequest{NodeKey: "AAAA", DiscoKey: newKey()}, nil); st != 400 {
		t.Fatalf("bad key: %d", st)
	}
	// Poll with a key the server does not have.
	if st, code := env.post("/api/v1/mesh/poll", tb, PollRequest{NodeKey: newKey()}, nil); st != 412 || code != "login_required" {
		t.Fatalf("poll before login: %d %s", st, code)
	}
	// A deleted node.
	env.mu.Lock()
	delete(env.nodes, "a")
	env.mu.Unlock()
	if st, code := env.post("/api/v1/mesh/poll", ta, PollRequest{NodeKey: ka}, nil); st != 401 || code != "node_unknown" {
		t.Fatalf("deleted node: %d %s", st, code)
	}
	// User tokens cannot log in as a node.
	pair, err := env.auth.GenerateUserToken(&auth.User{ID: "u", Email: "u@x", Role: "admin"})
	if err != nil {
		t.Fatal(err)
	}
	if st, _ := env.post("/api/v1/mesh/login", pair.AccessToken, LoginRequest{NodeKey: newKey(), DiscoKey: newKey()}, nil); st != 403 {
		t.Fatalf("user token: %d", st)
	}
}

func TestRequestedAddressAndKeyExpiry(t *testing.T) {
	env := newTestEnv(t)
	ta, tb := env.addNode("a"), env.addNode("b")
	ka := newKey()
	nm := env.login(ta, ka, func(r *LoginRequest) { r.RequestedAddresses = []string{"100.64.9.9/32"} })
	if nm.Self.Addresses[0] != "100.64.9.9/32" {
		t.Fatalf("requested address: %v", nm.Self.Addresses)
	}
	kb := newKey()
	env.login(tb, kb, nil)

	// After expiry A's key is refused and A disappears from B's map.
	env.mu.Lock()
	env.now = env.now.Add(25 * time.Hour)
	env.mu.Unlock()
	if st, code := env.post("/api/v1/mesh/poll", ta, PollRequest{NodeKey: ka}, nil); st != 409 || code != "key_expired" {
		t.Fatalf("expired poll: %d %s", st, code)
	}
	if st, code := env.post("/api/v1/mesh/login", ta, LoginRequest{NodeKey: ka, DiscoKey: newKey()}, nil); st != 409 || code != "key_expired" {
		t.Fatalf("expired login: %d %s", st, code)
	}
	// B's key expired too; B rotates.
	kb2 := newKey()
	nmB := env.login(tb, kb2, nil)
	if len(nmB.Peers) != 0 {
		t.Fatalf("expired peer listed: %+v", nmB.Peers)
	}
	if env.store.Verify(ka).Allowed || !env.store.Verify(kb2).Allowed || env.store.Verify(kb).Allowed {
		t.Fatal("verify after rotation")
	}
	// A rotates and keeps its address.
	nmA := env.login(ta, newKey(), nil)
	if nmA.Self.Addresses[0] != "100.64.9.9/32" || len(nmA.Peers) != 1 || nmA.Peers[0].NodeKey != kb2 {
		t.Fatalf("after rotation: %+v", nmA)
	}
}

func TestACLLimitsPeers(t *testing.T) {
	env := newTestEnv(t)
	env.rules = []config.ACLRule{{Action: "accept", Src: []string{"tag:admin"}, Dst: []string{"tag:server"}, Ports: []string{"22"}, Protocol: "tcp"}}
	tAdmin, tServer, tOther := env.addNode("admin", "admin"), env.addNode("server", "server"), env.addNode("other")
	kAdmin, kServer, kOther := newKey(), newKey(), newKey()
	env.login(tAdmin, kAdmin, nil)
	env.login(tServer, kServer, nil)
	nmOther := env.login(tOther, kOther, nil)
	if len(nmOther.Peers) != 0 {
		t.Fatalf("other sees %+v", nmOther.Peers)
	}
	nmAdmin := env.login(tAdmin, kAdmin, nil)
	if len(nmAdmin.Peers) != 1 || nmAdmin.Peers[0].NodeID != "server" || len(nmAdmin.PacketFilter) != 0 {
		t.Fatalf("admin: %+v", nmAdmin)
	}
	nmServer := env.login(tServer, kServer, nil)
	if len(nmServer.Peers) != 1 || nmServer.Peers[0].NodeID != "admin" || len(nmServer.PacketFilter) != 1 {
		t.Fatalf("server: %+v", nmServer)
	}
}

func TestDERPVerify(t *testing.T) {
	env := newTestEnv(t)
	ta := env.addNode("a")
	ka := newKey()
	env.login(ta, ka, nil)
	var vr VerifyResponse
	if st, _ := env.post("/api/v1/mesh/derp/verify", "wrong", VerifyRequest{NodeKey: ka}, nil); st != 401 {
		t.Fatalf("wrong key: %d", st)
	}
	if st, _ := env.post("/api/v1/mesh/derp/verify", env.verify, VerifyRequest{NodeKey: ka}, &vr); st != 200 || !vr.Allowed || vr.NodeID != "a" {
		t.Fatalf("known node: %d %+v", st, vr)
	}
	vr = VerifyResponse{}
	if st, _ := env.post("/api/v1/mesh/derp/verify", env.verify, VerifyRequest{NodeKey: newKey()}, &vr); st != 200 || vr.Allowed {
		t.Fatalf("unknown node: %d %+v", st, vr)
	}
	// A removed node is refused.
	env.store.Remove("a")
	vr = VerifyResponse{}
	if env.post("/api/v1/mesh/derp/verify", env.verify, VerifyRequest{NodeKey: ka}, &vr); vr.Allowed {
		t.Fatal("removed node allowed")
	}
}

func TestStateFileKeepsAddressesAndKeys(t *testing.T) {
	state := t.TempDir() + "/mesh.json"
	env := newTestEnvWith(t, state, "")
	ta, tb := env.addNode("a"), env.addNode("b")
	ka, kb := newKey(), newKey()
	env.login(ta, ka, nil)
	nmB := env.login(tb, kb, nil)
	bAddr := nmB.Self.Addresses[0]

	// Restart: the attacker logs in first, asking for B's address and
	// offering B's (public) node key.
	env2 := newTestEnvWith(t, state, "")
	tAtt := env2.addNode("attacker")
	if st, code := env2.post("/api/v1/mesh/login", tAtt, LoginRequest{NodeKey: kb, DiscoKey: newKey()}, nil); st != 409 || code != "key_in_use" {
		t.Fatalf("restored key claimed: %d %s", st, code)
	}
	nmAtt := env2.login(tAtt, newKey(), func(r *LoginRequest) { r.RequestedAddresses = []string{bAddr} })
	if nmAtt.Self.Addresses[0] == bAddr {
		t.Fatal("attacker got B's address after a restart")
	}
	tb2 := env2.addNode("b")
	if nm := env2.login(tb2, kb, nil); nm.Self.Addresses[0] != bAddr {
		t.Fatalf("B moved from %s to %s", bAddr, nm.Self.Addresses[0])
	}
	// Restored but not yet logged-in nodes are not peers.
	if nm := env2.login(tb2, kb, nil); len(nm.Peers) != 1 || nm.Peers[0].NodeID != "attacker" {
		t.Fatalf("peers after restart: %+v", nm.Peers)
	}
}

func TestDiscoKeyAndEndpointChecks(t *testing.T) {
	env := newTestEnv(t)
	ta, tb := env.addNode("a"), env.addNode("b")
	disco := newKey()
	nm := env.login(ta, newKey(), func(r *LoginRequest) {
		r.DiscoKey = disco
		r.Endpoints = []string{"127.0.0.1:1", "[fe80::1]:2", "169.254.1.1:3", "224.0.0.1:4", "0.0.0.0:5", "192.168.1.5:41641", "203.0.113.9:41641"}
	})
	_ = nm
	if st, code := env.post("/api/v1/mesh/login", tb, LoginRequest{NodeKey: newKey(), DiscoKey: disco}, nil); st != 409 || code != "disco_key_in_use" {
		t.Fatalf("shared disco key: %d %s", st, code)
	}
	nmB := env.login(tb, newKey(), nil)
	if eps := nmB.Peers[0].Endpoints; len(eps) != 2 || eps[0] != "192.168.1.5:41641" || eps[1] != "203.0.113.9:41641" {
		t.Fatalf("endpoints: %v", eps)
	}
}

func TestMeshDisabledAndRateLimit(t *testing.T) {
	env := newTestEnvWith(t, "", "no enrollment key")
	ta := env.addNode("a")
	if st, code := env.post("/api/v1/mesh/login", ta, LoginRequest{NodeKey: newKey(), DiscoKey: newKey()}, nil); st != 403 || code != "mesh_disabled" {
		t.Fatalf("disabled: %d %s", st, code)
	}
	env = newTestEnv(t)
	ta = env.addNode("a")
	ka := newKey()
	env.login(ta, ka, nil)
	limited := false
	for range 400 {
		if st, _ := env.post("/api/v1/mesh/poll", ta, PollRequest{Version: 1, NodeKey: ka}, nil); st == 429 {
			limited = true
			break
		}
	}
	if !limited {
		t.Fatal("polls were never rate limited")
	}
}
