package mesh

import (
	"bytes"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"slices"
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

// newTestEnvWith starts a control plane whose nodes are approved on their
// first login and whose ACL lets every node reach every other node.
func newTestEnvWith(t *testing.T, stateFile, disabled string) *testEnv {
	return newTestEnvOpts(t, envOpts{stateFile: stateFile, disabled: disabled, autoApprove: true})
}

type envOpts struct {
	stateFile, disabled string
	autoApprove         bool
}

var allowAllRules = []config.ACLRule{{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}}}

func newTestEnvOpts(t *testing.T, o envOpts) *testEnv {
	t.Helper()
	stateFile, disabled := o.stateFile, o.disabled
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	env := &testEnv{t: t, nodes: map[string]NodeMeta{}, now: time.Now(), verify: "derp-verify-key-for-tests", rules: allowAllRules}
	env.auth = auth.NewManager(config.AuthConfig{
		JWTSecret: "0123456789abcdef0123456789abcdef-test", TokenExpiry: time.Hour, RefreshExpiry: time.Hour, Issuer: "test",
	}, log)
	store, err := NewStore(Options{
		NodeKeyExpiry: 24 * time.Hour,
		StateFile:     stateFile,
		RequestRate:   50,
		AutoApprove:   o.autoApprove,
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
	e.nodes[id] = NodeMeta{Name: id, Hostname: id + "-host", Tags: tags, Identity: "enroll-key-" + id}
	e.mu.Unlock()
	tok, _, err := e.auth.GenerateToken(id, "")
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

func (e *testEnv) meshNodes(token string) (map[string]NodeStatus, bool) {
	e.t.Helper()
	req, _ := http.NewRequest("GET", e.srv.URL+"/api/v1/mesh/nodes", nil)
	req.Header.Set("Authorization", "Bearer "+token)
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		e.t.Fatal(err)
	}
	defer resp.Body.Close()
	var body struct {
		Nodes           []NodeStatus `json:"nodes"`
		RequireApproval bool         `json:"require_approval"`
	}
	if resp.StatusCode != 200 {
		e.t.Fatalf("GET /mesh/nodes: %d", resp.StatusCode)
	}
	if err := json.NewDecoder(resp.Body).Decode(&body); err != nil {
		e.t.Fatal(err)
	}
	out := map[string]NodeStatus{}
	for _, n := range body.Nodes {
		out[n.NodeID] = n
	}
	return out, body.RequireApproval
}

func TestNewNodesWaitForApproval(t *testing.T) {
	env := newTestEnvOpts(t, envOpts{})
	ta, tb := env.addNode("a"), env.addNode("b")
	ka, kb := newKey(), newKey()
	nmA := env.login(ta, ka, nil)
	nmB := env.login(tb, kb, nil)
	for name, nm := range map[string]*NetMap{"a": nmA, "b": nmB} {
		if !nm.Self.PendingApproval || len(nm.Peers) != 0 || len(nm.PacketFilter) != 0 || len(nm.Self.Addresses) != 2 {
			t.Fatalf("%s before approval: %+v", name, nm)
		}
	}
	if env.store.Verify(ka).Allowed || env.store.IsApproved("a") {
		t.Fatal("DERP relays for a node that is not approved")
	}

	user := env.userToken()
	nodes, require := env.meshNodes(user)
	if !require || len(nodes) != 2 || nodes["a"].Approved || nodes["b"].Approved {
		t.Fatalf("list before approval: %v %+v", require, nodes)
	}
	// Nodes cannot approve themselves.
	if st, _ := env.post("/api/v1/mesh/nodes/a/approve", ta, nil, nil); st != 403 {
		t.Fatalf("node approving itself: %d", st)
	}
	if st, code := env.post("/api/v1/mesh/nodes/nobody/approve", user, nil, nil); st != 404 || code != "node_unknown" {
		t.Fatalf("unknown node: %d %s", st, code)
	}
	env.addNode("c")
	if st, code := env.post("/api/v1/mesh/nodes/c/approve", user, nil, nil); st != 404 || code != "not_in_mesh" {
		t.Fatalf("node not in the mesh: %d %s", st, code)
	}

	// Approving A alone gives nobody a peer.
	var ns NodeStatus
	if st, _ := env.post("/api/v1/mesh/nodes/a/approve", user, nil, &ns); st != 200 || !ns.Approved || ns.ApprovedBy != "u@x" || ns.ApprovedAt == nil {
		t.Fatalf("approve a: %d %+v", st, ns)
	}
	if !env.store.Verify(ka).Allowed {
		t.Fatal("approved node refused by DERP verify")
	}

	// B is still pending; its waiting poll wakes up when B is approved
	// and then lists A.
	var nm NetMap
	env.post("/api/v1/mesh/poll", tb, PollRequest{Version: 0, NodeKey: kb}, &nm)
	if !nm.Self.PendingApproval || len(nm.Peers) != 0 {
		t.Fatalf("b sees peers before its approval: %+v", nm)
	}
	done := make(chan NetMap, 1)
	go func(version uint64) {
		var nm NetMap
		env.post("/api/v1/mesh/poll", tb, PollRequest{Version: version, NodeKey: kb}, &nm)
		done <- nm
	}(nm.Version)
	time.Sleep(50 * time.Millisecond)
	env.post("/api/v1/mesh/nodes/b/approve", user, nil, nil)
	select {
	case nm := <-done:
		if nm.Unchanged || nm.Self.PendingApproval || len(nm.Peers) != 1 || nm.Peers[0].NodeID != "a" || len(nm.PacketFilter) != 1 {
			t.Fatalf("b after approval: %+v", nm)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("poll did not wake up")
	}

	// Revoking B removes it from A's map and empties B's.
	if st, _ := env.post("/api/v1/mesh/nodes/b/revoke", user, nil, &ns); st != 200 || ns.Approved {
		t.Fatalf("revoke: %d %+v", st, ns)
	}
	var nmA2 NetMap
	env.post("/api/v1/mesh/poll", ta, PollRequest{Version: 0, NodeKey: ka}, &nmA2)
	if len(nmA2.Peers) != 0 || len(nmA2.PacketFilter) != 1 || nmA2.PacketFilter[0].Src[0] != "0.0.0.0/0" {
		t.Fatalf("a after revoking b: %+v", nmA2)
	}
	var nmB2 NetMap
	env.post("/api/v1/mesh/poll", tb, PollRequest{Version: 0, NodeKey: kb}, &nmB2)
	if !nmB2.Self.PendingApproval || len(nmB2.Peers) != 0 || env.store.Verify(kb).Allowed {
		t.Fatalf("b after revoke: %+v", nmB2)
	}
}

func TestApprovalFollowsEnrollmentIdentity(t *testing.T) {
	state := t.TempDir() + "/mesh.json"
	env := newTestEnvOpts(t, envOpts{stateFile: state})
	ta := env.addNode("a")
	ka := newKey()
	env.login(ta, ka, nil)
	user := env.userToken()
	if st, _ := env.post("/api/v1/mesh/nodes/a/approve", user, nil, nil); st != 200 {
		t.Fatal(st)
	}

	// After a restart the approval is still there for the same identity.
	env2 := newTestEnvOpts(t, envOpts{stateFile: state})
	ta2 := env2.addNode("a")
	if nm := env2.login(ta2, ka, nil); nm.Self.PendingApproval {
		t.Fatal("approval lost across a restart")
	}

	// Someone enrolls the same node ID with another key (the registry
	// forgets nodes on a restart): the approval does not carry over.
	env3 := newTestEnvOpts(t, envOpts{stateFile: state})
	tAtt := env3.addNode("a")
	env3.mu.Lock()
	m := env3.nodes["a"]
	m.Identity = "attacker-key"
	env3.nodes["a"] = m
	env3.mu.Unlock()
	nm := env3.login(tAtt, ka, nil)
	if !nm.Self.PendingApproval || env3.store.Verify(ka).Allowed {
		t.Fatalf("approval carried over to another identity: %+v", nm.Self)
	}
	nodes, _ := env3.meshNodes(env3.userToken())
	if n := nodes["a"]; n.Approved || !n.IdentityChanged {
		t.Fatalf("list: %+v", n)
	}
}

func TestEmptyACLAllowsNothing(t *testing.T) {
	env := newTestEnv(t)
	env.rules = nil
	ta, tb := env.addNode("a"), env.addNode("b")
	env.login(ta, newKey(), nil)
	nm := env.login(tb, newKey(), nil)
	if nm.Self.PendingApproval || len(nm.Peers) != 0 || len(nm.PacketFilter) != 0 {
		t.Fatalf("empty ACL: %+v", nm)
	}
}

func TestAutoApprove(t *testing.T) {
	env := newTestEnv(t)
	ta := env.addNode("a")
	ka := newKey()
	if nm := env.login(ta, ka, nil); nm.Self.PendingApproval {
		t.Fatal("auto approve left the node pending")
	}
	nodes, require := env.meshNodes(env.userToken())
	if require || !nodes["a"].Approved || nodes["a"].ApprovedBy != "auto" || !env.store.Verify(ka).Allowed {
		t.Fatalf("auto approve: %v %+v", require, nodes["a"])
	}
}

func TestCompaniesAreSeparateMeshes(t *testing.T) {
	env := newTestEnv(t) // the rules let everybody reach everybody
	place := func(id, company string) {
		env.mu.Lock()
		defer env.mu.Unlock()
		meta := env.nodes[id]
		meta.Company = company
		env.nodes[id] = meta
	}
	tokens, keys := map[string]string{}, map[string]string{}
	for _, id := range []string{"a1", "a2", "b1"} {
		tokens[id], keys[id] = env.addNode(id), newKey()
		place(id, id[:1])
		env.login(tokens[id], keys[id], nil)
	}
	peers := func(id string) []string {
		out := []string{}
		for _, p := range env.login(tokens[id], keys[id], nil).Peers {
			out = append(out, p.NodeID)
		}
		return out
	}
	if a, b := peers("a1"), peers("b1"); !slices.Equal(a, []string{"a2"}) || len(b) != 0 {
		t.Fatalf("a1 reaches %v, b1 reaches %v", a, b)
	}
	place("a2", "b")
	env.store.Changed()
	if a, b := peers("a1"), peers("b1"); len(a) != 0 || !slices.Equal(b, []string{"a2"}) {
		t.Fatalf("after a2 moved: a1 reaches %v, b1 reaches %v", a, b)
	}
}
