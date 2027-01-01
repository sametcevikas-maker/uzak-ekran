package auth

import (
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/companies"
)

type memSettings struct {
	values map[string]string
	fail   bool
}

func (m *memSettings) GetSetting(key string) (string, bool, error) {
	v, ok := m.values[key]
	return v, ok, nil
}

func (m *memSettings) SetSetting(key, value string) error {
	if m.fail {
		return errors.New("disk full")
	}
	m.values[key] = value
	return nil
}

func (m *memSettings) SetSettings(values map[string]string) error {
	for key, value := range values {
		if err := m.SetSetting(key, value); err != nil {
			return err
		}
	}
	return nil
}

const adminPass, newPass = "admin-password-1", "phone-password-1"

type accountsAPI struct {
	t       *testing.T
	m       *Manager
	users   *UserStore
	router  *gin.Engine
	removed []string
	added   []string
	changed []*User // as they are now
	firms   *companies.Store
	nodes   map[string]string // company by node ID
	send    Mail              // nil: mails go nowhere
}

func newAccountsAPI(t *testing.T, settings SettingsStore) *accountsAPI {
	t.Helper()
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	users, err := NewUserStore(nil, "admin@test.local", adminPass, log)
	if err != nil {
		t.Fatal(err)
	}
	if settings != nil {
		if _, err := users.Load(settings, log); err != nil {
			t.Fatal(err)
		}
	}
	a := &accountsAPI{t: t, m: newTestManager(t), users: users, router: gin.New(), nodes: map[string]string{}}
	if a.firms = companies.New(); settings != nil {
		if a.firms, err = companies.Load(settings.(companies.Settings)); err != nil {
			t.Fatal(err)
		}
	}
	a.m.SetUsers(users)
	mail := func(ctx context.Context, to, subject, text string) error {
		if a.send == nil {
			return nil
		}
		return a.send(ctx, to, subject, text)
	}
	RegisterUserRoutes(a.router.Group("/api/v1"), a.m, users, SignInOptions{
		Mail: mail, Log: log, Companies: a.firms,
		Removed: func(u *User) { a.removed = append(a.removed, u.ID) },
		Computers: func(company string) int {
			n := 0
			for _, of := range a.nodes {
				if of == company {
					n++
				}
			}
			return n
		},
	})
	RegisterAccountRoutes(a.router.Group("/api/v1"), a.m, users, AccountOptions{
		Companies:   a.firms,
		NodeCompany: func(id string) (string, bool) { c, ok := a.nodes[id]; return c, ok },
		Room:        func(company string, has int) bool { return !a.firms.SignedUp(company) || has < 2 },
		Changed: func(before, after *User) {
			if before == nil {
				a.added = append(a.added, after.ID)
			} else if after == nil {
				a.removed = append(a.removed, before.ID)
			} else {
				a.changed = append(a.changed, after)
			}
		},
		Mail: mail,
		Log:  log,
	})
	return a
}

func (a *accountsAPI) call(method, path, token, body string) (int, map[string]any) {
	a.t.Helper()
	req := httptest.NewRequest(method, "/api/v1"+path, strings.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	w := httptest.NewRecorder()
	a.router.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w.Code, out
}

func (a *accountsAPI) login(email, password string) (int, string, string) {
	a.t.Helper()
	status, body := a.call(http.MethodPost, "/auth/login", "", `{"email":"`+email+`","password":"`+password+`"}`)
	access, _ := body["access_token"].(string)
	refresh, _ := body["refresh_token"].(string)
	return status, access, refresh
}

func TestAddedAccountSignsInAndDeletingItRevokesIt(t *testing.T) {
	settings := &memSettings{values: map[string]string{}}
	a := newAccountsAPI(t, settings)
	_, admin, _ := a.login("admin@test.local", adminPass)

	status, body := a.call(http.MethodPost, "/auth/users", admin, `{"email":" Phone@Example.com ","password":"`+newPass+`"}`)
	if status != http.StatusCreated {
		t.Fatalf("add: %d %v", status, body)
	}
	added := body["user"].(map[string]any)
	id := added["id"].(string)
	if added["email"] != "phone@example.com" || added["role"] != RoleMember || added["builtin"] != false {
		t.Fatalf("added account: %v", added)
	}
	if len(a.added) != 1 || a.added[0] != id {
		t.Fatalf("added hook: %v", a.added)
	}
	if strings.Contains(settings.values[accountsKey], newPass) {
		t.Fatal("the password must be stored hashed")
	}

	// It survives a restart of the control plane.
	a = newAccountsAPI(t, settings)
	_, admin, _ = a.login("admin@test.local", adminPass)
	status, access, refresh := a.login("phone@example.com", newPass)
	if status != http.StatusOK {
		t.Fatalf("login after restart: %d", status)
	}
	if status, body = a.call(http.MethodGet, "/auth/users", access, ""); status != http.StatusOK || body["can_manage"] != false {
		t.Fatalf("member list: %d %v", status, body)
	}
	if strings.Contains(string(mustMarshal(t, body)), "$2a$") {
		t.Fatal("the list must not carry password hashes")
	}
	// A member cannot add or delete accounts.
	if status, _ = a.call(http.MethodPost, "/auth/users", access, `{"email":"x@example.com","password":"`+newPass+`"}`); status != http.StatusForbidden {
		t.Fatalf("member add: %d", status)
	}
	if status, _ = a.call(http.MethodDelete, "/auth/users/"+id, access, ""); status != http.StatusForbidden {
		t.Fatalf("member delete: %d", status)
	}

	if status, body = a.call(http.MethodDelete, "/auth/users/"+id, admin, ""); status != http.StatusOK {
		t.Fatalf("delete: %d %v", status, body)
	}
	if len(a.removed) != 1 || a.removed[0] != id {
		t.Fatalf("removed hook: %v", a.removed)
	}
	if status, _ = a.call(http.MethodGet, "/auth/me", access, ""); status != http.StatusUnauthorized {
		t.Fatalf("access token of a deleted account: %d", status)
	}
	// Adding the same email again must not revive the old tokens.
	a.call(http.MethodPost, "/auth/users", admin, `{"email":"phone@example.com","password":"`+newPass+`"}`)
	if status, _ = a.call(http.MethodPost, "/auth/refresh", "", `{"refresh_token":"`+refresh+`"}`); status != http.StatusUnauthorized {
		t.Fatalf("refresh token of a deleted account: %d", status)
	}
}

func mustMarshal(t *testing.T, v any) []byte {
	t.Helper()
	b, err := json.Marshal(v)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

func TestAccountRulesAreEnforced(t *testing.T) {
	settings := &memSettings{values: map[string]string{}}
	a := newAccountsAPI(t, settings)
	_, admin, _ := a.login("admin@test.local", adminPass)

	for _, c := range []struct {
		email, password string
		status          int
		code            string
	}{
		{"not-an-email", newPass, http.StatusBadRequest, "invalid_email"},
		{"Ad <a@example.com>", newPass, http.StatusBadRequest, "invalid_email"},
		{"a@example.com", "short", http.StatusBadRequest, "bad_password"},
		{"a@example.com", strings.Repeat("x", 73), http.StatusBadRequest, "bad_password"},
		{"ADMIN@test.local", newPass, http.StatusConflict, "email_taken"},
	} {
		body := string(mustMarshal(t, map[string]string{"email": c.email, "password": c.password}))
		status, out := a.call(http.MethodPost, "/auth/users", admin, body)
		if status != c.status || out["code"] != c.code {
			t.Errorf("%s / %d bytes: got %d %v, want %d %s", c.email, len(c.password), status, out, c.status, c.code)
		}
	}
	adminID := a.users.List()[0].ID
	if status, out := a.call(http.MethodDelete, "/auth/users/"+adminID, admin, ""); status != http.StatusConflict || out["code"] != "builtin_account" {
		t.Errorf("deleting the built-in account: %d %v", status, out)
	}

	// A change that cannot be saved is not made.
	settings.fail = true
	if status, _ := a.call(http.MethodPost, "/auth/users", admin, `{"email":"a@example.com","password":"`+newPass+`"}`); status != http.StatusInternalServerError {
		t.Errorf("add with a failing database: %d", status)
	}
	if n := len(a.users.List()); n != 1 {
		t.Errorf("accounts after a failed save: %d", n)
	}
}

func TestAccountsNeedStorage(t *testing.T) {
	a := newAccountsAPI(t, nil)
	_, admin, _ := a.login("admin@test.local", adminPass)
	if status, body := a.call(http.MethodGet, "/auth/users", admin, ""); status != http.StatusOK || body["available"] != false {
		t.Fatalf("list: %d %v", status, body)
	}
	status, body := a.call(http.MethodPost, "/auth/users", admin, `{"email":"a@example.com","password":"`+newPass+`"}`)
	if status != http.StatusConflict || body["code"] != "storage_required" {
		t.Fatalf("add without storage: %d %v", status, body)
	}
}

func TestUnreadableSavedAccountsAreNotOverwritten(t *testing.T) {
	settings := &memSettings{values: map[string]string{accountsKey: "not json"}}
	log := zap.NewNop().Sugar()
	users, err := NewUserStore(nil, "admin@test.local", adminPass, log)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := users.Load(settings, log); err == nil {
		t.Fatal("expected an error")
	}
	if _, err := users.Add(NewAccount{Email: "a@example.com", Password: newPass}); !errors.Is(err, ErrNoStorage) {
		t.Fatalf("add: %v", err)
	}
	if settings.values[accountsKey] != "not json" {
		t.Fatal("the saved value must stay")
	}
}

func TestGuestAccountsReachOnlyWhatNamesThem(t *testing.T) {
	settings := &memSettings{values: map[string]string{}}
	a := newAccountsAPI(t, settings)
	guard := func(kinds ...string) gin.HandlersChain {
		return gin.HandlersChain{a.m.GinMiddleware(), RequireKind(kinds...), func(c *gin.Context) { c.Status(http.StatusNoContent) }}
	}
	a.router.GET("/api/v1/computers", guard(KindUser)...)
	a.router.GET("/api/v1/meetings", guard(KindUser, KindMeeting)...)
	_, admin, _ := a.login("admin@test.local", adminPass)

	status, body := a.call(http.MethodPost, "/auth/users", admin, `{"email":"guest@example.com","password":"`+newPass+`","name":" Ali  Veli ","role":"meeting"}`)
	if added, _ := body["user"].(map[string]any); status != http.StatusCreated || added["role"] != RoleMeeting || added["name"] != "Ali Veli" {
		t.Fatalf("add: %d %v", status, body)
	}
	for _, bad := range []string{`"role":"owner"`, `"name":"` + strings.Repeat("a", maxNameLength+1) + `"`} {
		if status, body = a.call(http.MethodPost, "/auth/users", admin, `{"email":"b@example.com","password":"`+newPass+`",`+bad+`}`); status != http.StatusBadRequest {
			t.Errorf("%s: %d %v", bad, status, body)
		}
	}
	// A control plane from before meetings reads the other row, and must not find a member there.
	if strings.Contains(settings.values[accountsKey], "guest@example.com") {
		t.Fatal("the guest is saved among the members")
	}

	a = newAccountsAPI(t, settings) // restart
	a.router.GET("/api/v1/computers", guard(KindUser)...)
	a.router.GET("/api/v1/meetings", guard(KindUser, KindMeeting)...)
	status, access, refresh := a.login("guest@example.com", newPass)
	if status != http.StatusOK {
		t.Fatalf("login after a restart: %d", status)
	}
	if _, body = a.call(http.MethodPost, "/auth/refresh", "", `{"refresh_token":"`+refresh+`"}`); body["access_token"] == nil {
		t.Fatalf("refresh: %v", body)
	}
	renewed := body["access_token"].(string)
	for path, want := range map[string]int{
		"/meetings": http.StatusNoContent, "/auth/me": http.StatusOK,
		"/computers": http.StatusForbidden, "/auth/users": http.StatusForbidden,
	} {
		for name, token := range map[string]string{"first": access, "renewed": renewed} {
			if status, _ = a.call(http.MethodGet, path, token, ""); status != want {
				t.Errorf("%s with the %s token: %d, want %d", path, name, status, want)
			}
		}
	}

	_, admin, _ = a.login("admin@test.local", adminPass)
	id := ""
	for _, u := range a.users.List() {
		if u.Role == RoleMeeting {
			id = u.ID
		}
	}
	if status, _ = a.call(http.MethodDelete, "/auth/users/"+id, admin, ""); status != http.StatusOK || strings.Contains(settings.values[guestsKey], "guest@") {
		t.Fatalf("delete: %d %s", status, settings.values[guestsKey])
	}
	if status, _ = a.call(http.MethodGet, "/meetings", access, ""); status != http.StatusUnauthorized {
		t.Fatalf("access token of a deleted guest: %d", status)
	}
}
