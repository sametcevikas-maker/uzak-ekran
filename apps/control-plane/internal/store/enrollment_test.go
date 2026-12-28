package store

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/node"
)

const sharedKey = "shared-enrollment-key"

// server is the control plane's enrollment API on a real database file, with
// the routes main.go mounts. restart opens the same file again.
type server struct {
	t     *testing.T
	path  string
	db    *DB
	reg   *node.Registry
	h     http.Handler
	token string // panel user
	node  string // agent
	now   time.Time
	key   string // shared key, "" for one-time keys only
	firms *companies.Store
	by    node.Caller // who the panel user is
}

func newServer(t *testing.T, shared string) *server {
	s := &server{t: t, path: filepath.Join(t.TempDir(), "uzek.db"), now: time.Now(), key: shared, by: node.Caller{Email: "admin@x", Company: companies.Main, Others: func(string) bool { return true }}}
	s.restart()
	t.Cleanup(func() { s.db.Close() })
	return s
}

func (s *server) restart() {
	s.t.Helper()
	if s.db != nil {
		s.db.Close()
	}
	s.reg, _, s.db = restart(s.t, s.path)
	firms, err := companies.Load(s.db)
	if err != nil {
		s.t.Fatal(err)
	}
	s.firms = firms
	s.reg.UseCompanies(firms)
	log := zap.NewNop().Sugar()
	m := auth.NewManager(config.AuthConfig{
		JWTSecret: strings.Repeat("x", 48), Issuer: "test", TokenExpiry: time.Hour, RefreshExpiry: time.Hour,
	}, log)
	pair, err := m.GenerateUserToken(&auth.User{ID: "u1", Email: "admin@x"})
	if err != nil {
		s.t.Fatal(err)
	}
	s.token = pair.AccessToken
	if s.node, _, err = m.GenerateToken("pc-1", ""); err != nil {
		s.t.Fatal(err)
	}
	gin.SetMode(gin.TestMode)
	g := gin.New()
	g.POST("/register", node.EnrollHandler(s.reg, m, node.EnrollOptions{
		EnrollmentKey: s.key, TokenTTL: time.Hour, Now: func() time.Time { return s.now },
	}, log))
	admin := g.Group("", m.GinMiddleware(), auth.RequireKind(auth.KindUser))
	admin.DELETE("/nodes/:id", node.DeleteNodeHandler(s.reg, m))
	node.RegisterEnrollmentRoutes(admin, s.reg, "one_time", func(*gin.Context) node.Caller { return s.by })
	s.h = g
}

func (s *server) do(method, path, token, enrollKey string, body any) (int, map[string]any) {
	var buf bytes.Buffer
	_ = json.NewEncoder(&buf).Encode(body)
	req := httptest.NewRequest(method, path, &buf)
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	if enrollKey != "" {
		req.Header.Set("X-Enrollment-Key", enrollKey)
	}
	w := httptest.NewRecorder()
	s.h.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w.Code, out
}

func (s *server) panel(method, path string, body any) (int, map[string]any) {
	return s.do(method, path, s.token, "", body)
}

// newKey creates a one-time key in the panel and returns it with its ID.
func (s *server) newKey(expiresIn int) (key, id string) {
	s.t.Helper()
	code, out := s.panel(http.MethodPost, "/enrollment-keys", map[string]any{"label": "ofis", "expires_in": expiresIn})
	if code != http.StatusCreated {
		s.t.Fatalf("creating a key: %d %v", code, out)
	}
	return out["key"].(string), out["info"].(map[string]any)["id"].(string)
}

func (s *server) listedKey(id string) map[string]any {
	s.t.Helper()
	_, out := s.panel(http.MethodGet, "/enrollment-keys", nil)
	for _, k := range out["keys"].([]any) {
		if k := k.(map[string]any); k["id"] == id {
			return k
		}
	}
	s.t.Fatalf("key %s not listed: %v", id, out)
	return nil
}

// agent is a computer with its own key pair.
type agent struct {
	id   string
	priv *ecdsa.PrivateKey
	pub  string
}

func newAgent(t *testing.T, id string) agent {
	t.Helper()
	priv, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	der, err := x509.MarshalPKIXPublicKey(&priv.PublicKey)
	if err != nil {
		t.Fatal(err)
	}
	return agent{id, priv, base64.StdEncoding.EncodeToString(der)}
}

func (s *server) register(a agent, key string) (int, map[string]any) {
	ts := s.now.Unix()
	digest := sha256.Sum256(node.RegisterSignedMessage(a.id, a.pub, ts))
	sig, err := ecdsa.SignASN1(rand.Reader, a.priv, digest[:])
	if err != nil {
		s.t.Error(err)
	}
	return s.do(http.MethodPost, "/register", "", key, map[string]any{
		"node_id": a.id, "public_key": a.pub, "hostname": a.id + ".lan", "timestamp": ts,
		"signature": base64.StdEncoding.EncodeToString(sig),
	})
}

func (s *server) wantRegister(what string, a agent, key string, wantCode int, wantErr, wantReason string) {
	s.t.Helper()
	code, out := s.register(a, key)
	if code != wantCode || (wantErr != "" && out["code"] != wantErr) || (wantReason != "" && out["reason"] != wantReason) {
		s.t.Fatalf("%s: %d %v, want %d %s %s", what, code, out, wantCode, wantErr, wantReason)
	}
}

// The life of a one-time key: it enrolls one computer, which keeps starting
// with the same saved key, also after the control plane restarts.
func TestOneTimeKeyEnrollsOneComputer(t *testing.T) {
	s := newServer(t, "")
	pc1, pc2 := newAgent(t, "pc-1"), newAgent(t, "pc-2")

	s.wantRegister("no key", pc1, "", 401, "enrollment_key", "missing")
	s.wantRegister("made-up key", pc1, "UZK-00000-00000-00000-00000-00000", 401, "enrollment_key", "unknown")

	key, id := s.newKey(0)
	if k := s.listedKey(id); k["status"] != "active" || k["label"] != "ofis" || k["created_by"] != "admin@x" {
		t.Fatalf("new key listed as %v", k)
	}
	s.wantRegister("first computer, typed in lower case", pc1, strings.ToLower(key), 200, "", "")
	s.wantRegister("second computer", pc2, key, 401, "enrollment_key", "used")
	if k := s.listedKey(id); k["status"] != "used" || k["used_by"] != "pc-1" || k["used_at"] == nil {
		t.Fatalf("used key listed as %v", k)
	}

	s.wantRegister("agent restart", pc1, key, 200, "", "")
	s.restart()
	s.wantRegister("agent restart after a control plane restart", pc1, key, 200, "", "")
	s.wantRegister("second computer after a restart", pc2, key, 401, "enrollment_key", "used")
}

func TestAFullCompanyGetsNoMoreComputers(t *testing.T) {
	s := newServer(t, "")
	pc1, pc2 := newAgent(t, "pc-1"), newAgent(t, "pc-2")
	s.reg.SetRoom(func(company string, has int) bool { return company != companies.Main || has < 1 })
	key1, _ := s.newKey(0)
	key2, id2 := s.newKey(0) // made while there was room
	s.wantRegister("first computer", pc1, key1, 200, "", "")
	s.wantRegister("one too many", pc2, key2, 403, "too_many_computers", "")
	if k := s.listedKey(id2); k["status"] != "active" {
		t.Errorf("the refused key: %v", k)
	}
	if code, out := s.panel(http.MethodPost, "/enrollment-keys", map[string]any{}); code != 422 || out["code"] != "too_many_computers" {
		t.Errorf("another key: %d %v", code, out)
	}
	// Who is in stays in.
	s.wantRegister("agent restart", pc1, "", 200, "", "")
	if code, _ := s.panel(http.MethodDelete, "/nodes/pc-1", nil); code != 200 {
		t.Fatalf("deleting: %d", code)
	}
	s.wantRegister("once there is room", pc2, key2, 200, "", "")
}

func TestExpiredAndRevokedKeys(t *testing.T) {
	s := newServer(t, sharedKey)
	pc := newAgent(t, "pc-1")

	key, _ := s.newKey(3600)
	s.now = s.now.Add(time.Hour + time.Second)
	s.wantRegister("expired key", pc, key, 401, "enrollment_key", "expired")
	s.now = time.Now()

	key, id := s.newKey(3600)
	if code, out := s.panel(http.MethodDelete, "/enrollment-keys/"+id, nil); code != 200 || out["status"] != "revoked" {
		t.Fatalf("revoke: %d %v", code, out)
	}
	s.wantRegister("revoked key", pc, key, 401, "enrollment_key", "revoked")

	key, id = s.newKey(3600)
	s.wantRegister("one-time key next to a shared one", pc, key, 200, "", "")
	if code, out := s.panel(http.MethodDelete, "/enrollment-keys/"+id, nil); code != 409 || out["code"] != "key_used" {
		t.Fatalf("revoking a used key: %d %v", code, out)
	}
	if code, _ := s.panel(http.MethodDelete, "/enrollment-keys/nope", nil); code != 404 {
		t.Fatalf("revoking an unknown key: %d", code)
	}
	s.wantRegister("shared key still works", newAgent(t, "pc-2"), sharedKey, 200, "", "")
}

// A registration that fails for another reason must not cost the key.
func TestFailedRegistrationKeepsTheKey(t *testing.T) {
	s := newServer(t, sharedKey)
	s.wantRegister("pc-1", newAgent(t, "pc-1"), sharedKey, 200, "", "")
	key, id := s.newKey(0)

	s.wantRegister("taken node ID", newAgent(t, "pc-1"), key, 409, "node_id_taken", "")
	if code, out := s.do(http.MethodPost, "/register", "", key, map[string]any{"node_id": "pc-2", "public_key": "x"}); code != 401 || out["code"] != "signature_required" {
		t.Fatalf("unsigned with a one-time key: %d %v", code, out)
	}
	if _, err := s.db.db.Exec(`CREATE TRIGGER fail BEFORE INSERT ON nodes BEGIN SELECT RAISE(ABORT, 'disk full'); END`); err != nil {
		t.Fatal(err)
	}
	pc2 := newAgent(t, "pc-2")
	s.wantRegister("database error", pc2, key, 503, "storage", "")
	if _, ok := s.reg.Get("pc-2"); ok {
		t.Fatal("node registered although it was not saved")
	}
	if _, err := s.db.db.Exec(`DROP TRIGGER fail`); err != nil {
		t.Fatal(err)
	}
	if k := s.listedKey(id); k["status"] != "active" {
		t.Fatalf("key after failed registrations: %v", k)
	}
	s.wantRegister("key still good", pc2, key, 200, "", "")
}

func TestConcurrentUseOfOneKey(t *testing.T) {
	s := newServer(t, "")
	key, _ := s.newKey(0)
	const n = 12
	var wg sync.WaitGroup
	codes := make([]int, n)
	for i := range n {
		a := newAgent(t, fmt.Sprintf("pc-%d", i))
		wg.Add(1)
		go func() {
			defer wg.Done()
			codes[i], _ = s.register(a, key)
		}()
	}
	wg.Wait()
	ok := 0
	for _, c := range codes {
		if c == 200 {
			ok++
		} else if c != 401 {
			t.Errorf("unexpected status %d", c)
		}
	}
	if ok != 1 || len(s.reg.List()) != 1 {
		t.Fatalf("%d computers enrolled with one key (%v), %d nodes", ok, codes, len(s.reg.List()))
	}
}

func TestDeletedComputerStaysOutUntilLetBackIn(t *testing.T) {
	s := newServer(t, sharedKey)
	pc := newAgent(t, "pc-1")
	s.wantRegister("enroll", pc, sharedKey, 200, "", "")
	if code, out := s.panel(http.MethodDelete, "/nodes/pc-1", nil); code != 200 {
		t.Fatalf("delete: %d %v", code, out)
	}
	s.wantRegister("deleted, shared key", pc, sharedKey, 403, "node_blocked", "")
	s.restart()
	s.wantRegister("deleted, after a restart", pc, sharedKey, 403, "node_blocked", "")

	// A new one-time key lets it back in and lifts the block for good.
	key, _ := s.newKey(0)
	s.wantRegister("deleted, one-time key", pc, key, 200, "", "")
	s.restart()
	s.wantRegister("back in", pc, key, 200, "", "")

	// So does unblocking it in the panel.
	s.panel(http.MethodDelete, "/nodes/pc-1", nil)
	s.wantRegister("deleted again, used key", pc, key, 403, "node_blocked", "")
	_, out := s.panel(http.MethodGet, "/blocked-nodes", nil)
	nodes := out["nodes"].([]any)
	if len(nodes) != 1 {
		t.Fatalf("blocked nodes: %v", out)
	}
	b := nodes[0].(map[string]any)
	if b["node_id"] != "pc-1" || b["hostname"] != "pc-1.lan" || b["blocked_by"] != "admin@x" {
		t.Fatalf("blocked node: %v", b)
	}
	if code, out := s.panel(http.MethodDelete, "/blocked-nodes/"+b["id"].(string), nil); code != 200 {
		t.Fatalf("unblock: %d %v", code, out)
	}
	if code, _ := s.panel(http.MethodDelete, "/blocked-nodes/"+b["id"].(string), nil); code != 404 {
		t.Fatalf("unblock twice: %d", code)
	}
	// Its configuration still holds the used key: the signature lets it in.
	s.restart()
	s.wantRegister("unblocked, used key", pc, key, 200, "", "")
}

func TestEnrollmentAPIInput(t *testing.T) {
	s := newServer(t, "")
	for _, body := range []map[string]any{
		{"expires_in": 60},                  // under MinKeyTTL
		{"expires_in": 31 * 24 * 3600},      // over MaxKeyTTL
		{"expires_in": -1},                  //
		{"expires_in": int64(1) << 60},      // would overflow a Duration
		{"label": strings.Repeat("ş", 101)}, // too long
		{"label": 5},                        // not a string
	} {
		if code, out := s.panel(http.MethodPost, "/enrollment-keys", body); code != 400 {
			t.Errorf("%v: %d %v", body, code, out)
		}
	}
	if code, _ := s.panel(http.MethodPost, "/enrollment-keys", map[string]any{"label": strings.Repeat("ş", 100)}); code != 201 {
		t.Errorf("a 100 character label: %d", code)
	}
	// Agents must not manage keys, whatever token they hold.
	for _, r := range [][2]string{{"GET", "/enrollment-keys"}, {"POST", "/enrollment-keys"}, {"DELETE", "/enrollment-keys/x"}, {"GET", "/blocked-nodes"}, {"DELETE", "/blocked-nodes/x"}} {
		if code, _ := s.do(r[0], r[1], s.node, "", map[string]any{}); code != 403 {
			t.Errorf("%v with a node token: %d", r, code)
		}
		if code, _ := s.do(r[0], r[1], "", "", map[string]any{}); code != 401 {
			t.Errorf("%v without a token: %d", r, code)
		}
	}
}

func TestKeyIsNotStored(t *testing.T) {
	s := newServer(t, "")
	key, id := s.newKey(0)
	var hash string
	if err := s.db.db.QueryRow(`SELECT key_hash FROM enrollment_keys WHERE id = ?`, id).Scan(&hash); err != nil {
		t.Fatal(err)
	}
	if len(hash) != 64 || strings.Contains(strings.ToUpper(hash), strings.Split(key, "-")[1]) {
		t.Fatalf("stored %q for %q", hash, key)
	}
	if k := s.listedKey(id); strings.Contains(fmt.Sprint(k), hash) {
		t.Fatalf("the list gives the hash away: %v", k)
	}
}

func TestOldKeysAreDropped(t *testing.T) {
	db, _ := openTemp(t)
	now := time.Now()
	add := func(id string, created time.Time) {
		t.Helper()
		if err := db.CreateEnrollmentKey(node.EnrollmentKey{ID: id, CreatedAt: created, ExpiresAt: created.Add(time.Hour)}, "hash-"+id); err != nil {
			t.Fatal(err)
		}
	}
	add("ancient", now.Add(-node.KeyHistory-2*time.Hour))
	add("old", now.Add(-node.KeyHistory+time.Hour))
	add("new", now)
	keys, err := db.EnrollmentKeys()
	if err != nil || len(keys) != 2 || keys[0].ID != "new" || keys[1].ID != "old" {
		t.Fatalf("keys %+v, %v", keys, err)
	}
}

// A database written before ADR-006 keeps its nodes, and they go on without
// a new key: this is what the running installation will do.
func TestUpgradeFromSchema1(t *testing.T) {
	all := migrations
	migrations = all[:1]
	path := filepath.Join(t.TempDir(), "uzek.db")
	old, err := Open(path)
	migrations = all
	if err != nil {
		t.Fatal(err)
	}
	pc := newAgent(t, "pc-1")
	if err := old.SaveNode(sampleNode(pc.id, pc.pub)); err != nil {
		t.Fatal(err)
	}
	old.Close()

	s := &server{t: t, path: path, now: time.Now()} // the shared key is gone too
	s.restart()
	defer func() { s.db.Close() }()
	if v, _ := s.db.SchemaVersion(); v != 2 {
		t.Fatalf("schema version %d", v)
	}
	s.wantRegister("node from the old database, old shared key", pc, "the-old-shared-key", 200, "", "")
	s.wantRegister("new computer, old shared key", newAgent(t, "pc-2"), "the-old-shared-key", 401, "enrollment_key", "unknown")
}

func TestAKeysCompanyGetsTheComputer(t *testing.T) {
	s := newServer(t, sharedKey)
	beta, err := s.firms.Add("Beta", "admin@x")
	if err != nil {
		t.Fatal(err)
	}
	operator, boss := s.by, node.Caller{Email: "boss@beta", Company: beta.ID}
	company := func(id string) string { c, _ := s.reg.Company(id); return c }

	s.by = boss
	key, keyID := s.newKey(0)
	if code, out := s.panel(http.MethodPost, "/enrollment-keys", map[string]any{"company": companies.Main}); code != 404 {
		t.Fatalf("a key for another company: %d %v", code, out)
	}
	pc, own := newAgent(t, "beta-pc"), newAgent(t, "main-pc")
	s.wantRegister("Beta's computer", pc, key, 200, "", "")
	s.wantRegister("shared key", own, sharedKey, 200, "", "")
	if company("beta-pc") != beta.ID || company("main-pc") != companies.Main {
		t.Fatalf("beta-pc is in %s, main-pc in %s", company("beta-pc"), company("main-pc"))
	}

	// Each side manages its own keys and blocked computers.
	s.by = operator
	_, mainKey := s.newKey(0)
	if k := s.listedKey(keyID); k["company"] != beta.ID {
		t.Fatalf("the server's admin sees %v", k)
	}
	s.panel(http.MethodDelete, "/nodes/beta-pc", nil)
	s.panel(http.MethodDelete, "/nodes/main-pc", nil)
	s.by = boss
	_, out := s.panel(http.MethodGet, "/enrollment-keys", nil)
	if keys := out["keys"].([]any); len(keys) != 1 {
		t.Fatalf("Beta sees the keys %v", keys)
	}
	if code, _ := s.panel(http.MethodDelete, "/enrollment-keys/"+mainKey, nil); code != 404 {
		t.Fatalf("Beta revokes another company's key: %d", code)
	}
	_, out = s.panel(http.MethodGet, "/blocked-nodes", nil)
	if nodes := out["nodes"].([]any); len(nodes) != 1 || nodes[0].(map[string]any)["node_id"] != "beta-pc" {
		t.Fatalf("Beta sees the blocked computers %v", nodes)
	}
	if code, _ := s.panel(http.MethodDelete, "/blocked-nodes/"+node.BlockID(own.pub), nil); code != 404 {
		t.Fatalf("Beta lets another company's computer in: %d", code)
	}

	// A computer that is let back in is where it was, also after a restart.
	s.restart()
	if code, out := s.panel(http.MethodDelete, "/blocked-nodes/"+node.BlockID(pc.pub), nil); code != 200 {
		t.Fatalf("unblock: %d %v", code, out)
	}
	if got := company("beta-pc"); got != beta.ID {
		t.Fatalf("back in, but in %s", got)
	}
	s.wantRegister("back in", pc, key, 200, "", "")

	// The key of a company that is deleted meanwhile lets nobody in.
	gamma, _ := s.firms.Add("Gamma", "")
	s.by = node.Caller{Company: gamma.ID}
	key, _ = s.newKey(0)
	if err := s.firms.Remove(gamma.ID); err != nil {
		t.Fatal(err)
	}
	s.wantRegister("a deleted company's key", newAgent(t, "gamma-pc"), key, 401, "enrollment_key", "")
	if _, ok := s.reg.Company("gamma-pc"); ok {
		t.Fatal("the computer is registered")
	}
	s.wantRegister("an address like a panel user's", newAgent(t, "user:u_1:x"), sharedKey, 400, "", "")
}

// Every key is written to the database, also one that nobody uses.
func TestKeysOfWhoSignedUpAreLimited(t *testing.T) {
	s := newServer(t, "")
	firm, err := s.firms.SignUp("Can", companies.KindPersonal, "can@x.com")
	if err != nil {
		t.Fatal(err)
	}
	made := func(company string) int {
		for n := range 40 {
			if code, out := s.panel(http.MethodPost, "/enrollment-keys", map[string]any{"company": company}); code != 201 {
				if code != 429 || out["code"] != "too_many_keys" {
					t.Fatalf("key %d: %d %v", n, code, out)
				}
				return n
			}
		}
		return 40
	}
	if n := made(firm.ID); n != 30 {
		t.Errorf("%d keys in a day", n)
	}
	if n := made(companies.Main); n != 40 {
		t.Errorf("who runs the server got %d keys", n)
	}
}
