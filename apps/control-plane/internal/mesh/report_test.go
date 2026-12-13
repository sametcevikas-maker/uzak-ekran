package mesh

import (
	"encoding/json"
	"net/http"
	"testing"
	"time"

	"uzek.local/control-plane/internal/auth"
)

func (e *testEnv) userToken() string {
	e.t.Helper()
	pair, err := e.auth.GenerateUserToken(&auth.User{ID: "u", Email: "u@x", Role: "admin"})
	if err != nil {
		e.t.Fatal(err)
	}
	return pair.AccessToken
}

func (e *testEnv) paths(token string) (int, PathsResponse) {
	e.t.Helper()
	req, _ := http.NewRequest("GET", e.srv.URL+"/api/v1/mesh/paths", nil)
	req.Header.Set("Authorization", "Bearer "+token)
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		e.t.Fatal(err)
	}
	defer resp.Body.Close()
	var out PathsResponse
	if resp.StatusCode == http.StatusOK {
		if err := json.NewDecoder(resp.Body).Decode(&out); err != nil {
			e.t.Fatal(err)
		}
	}
	return resp.StatusCode, out
}

func TestPathReports(t *testing.T) {
	env := newTestEnv(t)
	ta, tb, tc := env.addNode("a"), env.addNode("b"), env.addNode("c")
	ka, kb, kc := newKey(), newKey(), newKey()
	env.login(ta, ka, nil)
	env.login(tb, kb, nil)
	env.login(tc, kc, nil)
	user := env.userToken()

	// Before any report: every node, no paths.
	st, res := env.paths(user)
	if st != 200 || len(res.Nodes) != 3 || !res.Nodes[0].ReportedAt.IsZero() || len(res.Nodes[0].Peers) != 0 {
		t.Fatalf("before reports: %d %+v", st, res)
	}

	hs := env.now.Add(-10 * time.Second)
	rep := StatusReport{
		NodeKey: ka,
		DERP:    []DERPReport{{URL: "wss://derp.test/derp", Home: true, Connected: true}, {URL: "javascript:alert(1)"}},
		Peers: []PeerReport{
			{NodeKey: kb, Path: "direct", Addr: "[::ffff:198.51.100.7]:41641", LatencyMs: 12.34567, Active: true, LastHandshake: hs, RxBytes: 10, TxBytes: 20},
			{NodeKey: kc, Path: "derp", Addr: "203.0.113.1:1", LatencyMs: 5, DERP: "wss://derp.test/derp"},
			{NodeKey: kb, Path: "none"},         // duplicate: ignored
			{NodeKey: newKey(), Path: "direct"}, // unknown peer: dropped
			{NodeKey: ka, Path: "direct"},       // itself: dropped
		},
	}
	if st, code := env.post("/api/v1/mesh/status", ta, rep, nil); st != 200 {
		t.Fatalf("report: %d %s", st, code)
	}
	// B reports a strange path name and a handshake in the future.
	if st, code := env.post("/api/v1/mesh/status", tb, StatusReport{NodeKey: kb, Peers: []PeerReport{
		{NodeKey: ka, Path: "teleport", Addr: "198.51.100.1:5", LastHandshake: env.now.Add(time.Hour)},
	}}, nil); st != 200 {
		t.Fatalf("report b: %d %s", st, code)
	}

	_, res = env.paths(user)
	a := res.Nodes[0]
	if a.NodeID != "a" || a.ReportedAt.IsZero() || a.Stale || !a.Online || len(a.Addresses) != 2 || a.Addresses[0] != "100.64.0.1" {
		t.Fatalf("a: %+v", a)
	}
	if len(a.DERP) != 1 || !a.DERP[0].Connected {
		t.Fatalf("a derp: %+v", a.DERP)
	}
	if len(a.Peers) != 2 {
		t.Fatalf("a peers: %+v", a.Peers)
	}
	pb, pc := a.Peers[0], a.Peers[1]
	if pb.NodeID != "b" || pb.Name != "b" || pb.Path != PathDirect || pb.Addr != "198.51.100.7:41641" || pb.LatencyMs != 12.346 ||
		!pb.LastHandshake.Equal(hs) || pb.RxBytes != 10 || pb.TxBytes != 20 || !pb.Active {
		t.Fatalf("a->b: %+v", pb)
	}
	// A relayed path has no address or latency.
	if pc.NodeID != "c" || pc.Path != PathDERP || pc.Addr != "" || pc.LatencyMs != 0 || pc.DERP != "wss://derp.test/derp" {
		t.Fatalf("a->c: %+v", pc)
	}
	b := res.Nodes[1]
	if len(b.Peers) != 1 || b.Peers[0].Path != PathNone || b.Peers[0].Addr != "" || !b.Peers[0].LastHandshake.IsZero() {
		t.Fatalf("b: %+v", b)
	}
	if c := res.Nodes[2]; !c.ReportedAt.IsZero() {
		t.Fatalf("c never reported: %+v", c)
	}

	// An old report is stale.
	env.mu.Lock()
	env.now = env.now.Add(2 * time.Minute)
	env.mu.Unlock()
	if _, res = env.paths(user); !res.Nodes[0].Stale {
		t.Fatalf("expected stale: %+v", res.Nodes[0])
	}

	// A deleted node disappears, also from the other nodes' peers.
	env.mu.Lock()
	delete(env.nodes, "b")
	env.mu.Unlock()
	env.store.Remove("b")
	_, res = env.paths(user)
	if len(res.Nodes) != 2 || len(res.Nodes[0].Peers) != 1 || res.Nodes[0].Peers[0].NodeID != "c" {
		t.Fatalf("after delete: %+v", res.Nodes)
	}
}

func TestPathReportErrors(t *testing.T) {
	env := newTestEnv(t)
	ta := env.addNode("a")
	ka := newKey()

	// Before login.
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: ka}, nil); st != 412 || code != "login_required" {
		t.Fatalf("before login: %d %s", st, code)
	}
	env.login(ta, ka, nil)
	// A key the node no longer uses (an engine that was replaced).
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: newKey()}, nil); st != 412 || code != "login_required" {
		t.Fatalf("old key: %d %s", st, code)
	}
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: "x"}, nil); st != 400 || code != "bad_request" {
		t.Fatalf("bad key: %d %s", st, code)
	}
	many := StatusReport{NodeKey: ka, Peers: make([]PeerReport, MaxReportPeers+1)}
	if st, _ := env.post("/api/v1/mesh/status", ta, many, nil); st != 400 {
		t.Fatalf("too many peers: %d", st)
	}
	// Users cannot report, nodes cannot read.
	user := env.userToken()
	if st, _ := env.post("/api/v1/mesh/status", user, StatusReport{NodeKey: ka}, nil); st != 403 {
		t.Fatalf("user report: %d", st)
	}
	if st, _ := env.paths(ta); st != 403 {
		t.Fatalf("node read: %d", st)
	}
	if st, _ := env.paths(""); st != 401 {
		t.Fatalf("anonymous read: %d", st)
	}
}

func TestPathReportsMeshDisabled(t *testing.T) {
	env := newTestEnvWith(t, "", "no enrollment key")
	ta := env.addNode("a")
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: newKey()}, nil); st != 403 || code != "mesh_disabled" {
		t.Fatalf("disabled report: %d %s", st, code)
	}
	st, res := env.paths(env.userToken())
	if st != 200 || res.Disabled == "" || res.Nodes == nil {
		t.Fatalf("disabled paths: %d %+v", st, res)
	}
}

func TestPathReportsNeedApproval(t *testing.T) {
	env := newTestEnvOpts(t, envOpts{})
	ta := env.addNode("a")
	ka := newKey()
	env.login(ta, ka, nil)
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: ka}, nil); st != 403 || code != "not_approved" {
		t.Fatalf("pending node report: %d %s", st, code)
	}
	if st, _ := env.post("/api/v1/mesh/nodes/a/approve", env.userToken(), nil, nil); st != 200 {
		t.Fatal(st)
	}
	if st, code := env.post("/api/v1/mesh/status", ta, StatusReport{NodeKey: ka}, nil); st != 200 {
		t.Fatalf("approved node report: %d %s", st, code)
	}
}
