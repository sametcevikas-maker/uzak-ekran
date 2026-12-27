package access

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/sharing"
	"uzek.local/control-plane/internal/store"
)

// server has two companies, Main and beta, each with two computers and people:
// "admin" runs the server, "boss" is beta's admin, "ayse" and "worker" are
// members who were given pc-1 and beta-1.
type server struct {
	*Guard
	t     *testing.T
	beta  string
	ids   map[string]string
	moved []string
	// The computers and accounts Shared was called with.
	told, toldPeople []string
	router           *gin.Engine

	db       *store.DB
	signedIn *SignedIn
}

func newServer(t *testing.T) *server {
	t.Helper()
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	db, err := store.Open(filepath.Join(t.TempDir(), "uzek.db"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	firms, err := companies.Load(db)
	if err != nil {
		t.Fatal(err)
	}
	shared, err := sharing.Load(db)
	if err != nil {
		t.Fatal(err)
	}
	nodes := node.NewRegistry(log)
	nodes.UseCompanies(firms)
	nodes.SetPersister(db)
	users, err := auth.NewUserStore(nil, "admin@x.com", "admin-password", log)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := users.Load(db, log); err != nil {
		t.Fatal(err)
	}
	s := &server{t: t, Guard: &Guard{Users: users, Nodes: nodes, Companies: firms, Sharing: shared, Log: log}, ids: map[string]string{"admin": users.List()[0].ID}}
	s.Moved = func(id string) { s.moved = append(s.moved, id) }
	s.Shared = func(nodes, users []string) {
		s.told, s.toldPeople = append(s.told, nodes...), append(s.toldPeople, users...)
	}

	beta, err := firms.Add("Beta", "")
	if err != nil {
		t.Fatal(err)
	}
	s.beta = beta.ID
	for _, id := range []string{"pc-1", "pc-2", "beta-1", "beta-2"} {
		if _, err := nodes.RegisterSimple(id, "key-"+id, id); err != nil {
			t.Fatal(err)
		}
		if strings.HasPrefix(id, "beta") {
			if err := nodes.Move(id, s.beta, ""); err != nil {
				t.Fatal(err)
			}
		}
	}
	for name, a := range map[string]auth.NewAccount{
		"ayse":   {Access: auth.Access{Computers: []string{"pc-1"}}},
		"guest":  {Access: auth.Access{Role: auth.RoleMeeting}},
		"boss":   {Access: auth.Access{Role: auth.RoleCompanyAdmin}, Company: s.beta},
		"worker": {Access: auth.Access{Computers: []string{"beta-1"}}, Company: s.beta},
	} {
		a.Email, a.Password = name+"@x.com", "some-password"
		u, err := users.Add(a)
		if err != nil {
			t.Fatal(err)
		}
		s.ids[name] = u.ID
	}

	s.router = gin.New()
	r := s.router.Group("", func(c *gin.Context) { c.Set(auth.CtxUserID, s.ids[c.GetHeader("X-User")]) })
	done := func(c *gin.Context) { c.Status(http.StatusNoContent) }
	s.db = db
	if s.signedIn, err = NewSignedIn(s.Guard, db); err != nil {
		t.Fatal(err)
	}
	s.signedIn.RegisterRoutes(r)
	r.GET("/nodes", node.ListNodesHandler(nodes, s.Listed, s.signedIn.Of))
	r.GET("/nodes/:id", s.UseNode, done)
	r.DELETE("/nodes/:id", s.ManageNode, done)
	r.GET("/enrollment-keys", s.Managers, done)
	r.GET("/policy", s.Operators, done)
	s.RegisterCompanyRoutes(r)
	s.RegisterSharingRoutes(r)
	return s
}

func (s *server) call(as, method, path, body string) (int, map[string]any) {
	s.t.Helper()
	req := httptest.NewRequest(method, path, strings.NewReader(body))
	req.Header.Set("X-User", as)
	w := httptest.NewRecorder()
	s.router.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w.Code, out
}

func (s *server) want(as, method, path, body string, status int, code string) map[string]any {
	s.t.Helper()
	got, out := s.call(as, method, path, body)
	if c, _ := out["code"].(string); got != status || c != code {
		s.t.Errorf("%s %s by %s: %d %v, want %d %q", method, path, as, got, out, status, code)
	}
	return out
}

func (s *server) computers(as string) []string {
	s.t.Helper()
	ids := []string{}
	for _, n := range s.want(as, "GET", "/nodes", "", 200, "")["nodes"].([]any) {
		ids = append(ids, n.(map[string]any)["id"].(string))
	}
	slices.Sort(ids)
	return ids
}

func TestEverybodySeesTheirOwnComputers(t *testing.T) {
	s := newServer(t)
	for who, want := range map[string][]string{
		"admin": {"beta-1", "beta-2", "pc-1", "pc-2"}, "ayse": {"pc-1"}, "guest": {},
		"boss": {"beta-1", "beta-2"}, "worker": {"beta-1"}, "nobody": {},
	} {
		if got := s.computers(who); !slices.Equal(got, want) {
			t.Errorf("%s sees %v, want %v", who, got, want)
		}
	}
	for _, c := range []struct {
		who, method, path string
		status            int
		code              string
	}{
		{"ayse", "GET", "/nodes/pc-1", 204, ""},
		{"ayse", "GET", "/nodes/pc-2", 404, "node_not_found"},
		{"ayse", "GET", "/nodes/none", 404, "node_not_found"},
		{"boss", "GET", "/nodes/pc-1", 404, "node_not_found"},
		{"ayse", "DELETE", "/nodes/pc-1", 403, "not_admin"},
		{"worker", "DELETE", "/nodes/beta-1", 403, "not_admin"},
		{"boss", "DELETE", "/nodes/beta-2", 204, ""},
		{"boss", "DELETE", "/nodes/pc-1", 404, "node_not_found"},
		{"admin", "DELETE", "/nodes/beta-1", 204, ""},
		{"boss", "GET", "/enrollment-keys", 204, ""},
		{"worker", "GET", "/enrollment-keys", 403, "not_admin"},
		{"boss", "GET", "/policy", 403, "not_operator"},
		{"admin", "GET", "/policy", 204, ""},
	} {
		s.want(c.who, c.method, c.path, "", c.status, c.code)
	}
	if got := s.UsersOf("beta-1"); len(got) != 3 || slices.Contains(got, s.ids["ayse"]) {
		t.Errorf("beta-1 is told that %v may use it", got)
	}
}

func TestSignalingNeedsTheRightToTheComputer(t *testing.T) {
	s := newServer(t)
	of := func(name string) string { return Address(s.ids[name], "socket") }
	for _, c := range []struct {
		from, to string
		want     bool
	}{
		{of("ayse"), "pc-1", true}, {"pc-1", of("ayse"), true},
		{of("ayse"), "pc-2", false}, {"pc-2", of("ayse"), false},
		{of("ayse"), "beta-1", false}, {of("boss"), "pc-1", false}, {of("boss"), "beta-2", true},
		{of("admin"), "beta-1", true}, {of("guest"), "pc-1", false},
		{of("ayse"), of("admin"), false}, {of("ayse"), "none", false}, {"none", of("admin"), false},
		{"user::", "pc-1", false}, {"user:" + s.ids["ayse"], "pc-1", true},
		{"pc-1", "pc-2", false}, {"pc-1", "beta-1", false}, {"pc-1", "panel", false},
	} {
		if got := s.MaySignal(c.from, c.to); got != c.want {
			t.Errorf("%s to %s: %v", c.from, c.to, got)
		}
	}
	s.NodesSignal = true // development
	if !s.MaySignal("pc-1", "pc-2") || s.MaySignal("pc-1", "beta-1") {
		t.Error("computers signal each other within a company only")
	}
}

func TestCompanyRoutes(t *testing.T) {
	s := newServer(t)
	list := func(as string) int {
		return len(s.want(as, "GET", "/companies", "", 200, "")["companies"].([]any))
	}
	if list("admin") != 2 || list("boss") != 1 || list("ayse") != 1 {
		t.Error("everybody but the server's admin sees their own company only")
	}
	for _, c := range []struct{ method, path, body string }{
		{"POST", "/companies", `{"name":"x"}`}, {"PUT", "/companies/" + s.beta, `{"name":"x"}`},
		{"DELETE", "/companies/" + s.beta, ""}, {"PUT", "/nodes/beta-1/company", `{"company":"main"}`},
	} {
		s.want("boss", c.method, c.path, c.body, 403, "not_operator")
	}
	s.want("admin", "POST", "/companies", `{"name":"beta"}`, 409, "name_taken")
	s.want("admin", "POST", "/companies", `{"name":""}`, 400, "bad_name")
	made := s.want("admin", "POST", "/companies", `{"name":"Gamma"}`, 201, "")["company"].(map[string]any)
	gamma := made["id"].(string)
	s.want("admin", "PUT", "/companies/"+gamma, `{"name":"Gama"}`, 200, "")
	s.want("admin", "DELETE", "/companies/"+s.beta, "", 409, "company_in_use")
	s.want("admin", "DELETE", "/companies/main", "", 409, "main_company")

	// Moving a computer takes it from everybody who had it.
	s.want("admin", "PUT", "/nodes/none/company", `{"company":"`+gamma+`"}`, 404, "node_not_found")
	s.want("admin", "PUT", "/nodes/pc-1/company", `{"company":"none"}`, 404, "company_not_found")
	s.want("admin", "PUT", "/nodes/pc-1/company", `{"company":"`+gamma+`"}`, 200, "")
	s.want("admin", "PUT", "/nodes/pc-1/company", `{"company":"`+gamma+`"}`, 200, "")
	if got := s.computers("ayse"); len(got) != 0 || !slices.Equal(s.moved, []string{"pc-1"}) {
		t.Errorf("ayse still sees %v; moved %v", got, s.moved)
	}
	s.want("admin", "DELETE", "/companies/"+gamma, "", 409, "company_in_use")
	s.want("admin", "PUT", "/nodes/pc-1/company", `{"company":"main"}`, 200, "")
	if got := s.computers("ayse"); len(got) != 0 {
		t.Errorf("ayse has %v back without being given it", got)
	}

	key, k, err := s.Nodes.CreateKey("x", "", gamma, 0)
	if err != nil || key == "" {
		t.Fatal(err)
	}
	s.want("admin", "DELETE", "/companies/"+gamma, "", 200, "")
	keys, _ := s.Nodes.Keys()
	if i := slices.IndexFunc(keys, func(e node.EnrollmentKey) bool { return e.ID == k.ID }); i < 0 || keys[i].RevokedAt == nil {
		t.Error("the deleted company's key still works")
	}
}
