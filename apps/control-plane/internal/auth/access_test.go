package auth

import (
	"encoding/json"
	"net/http"
	"slices"
	"strings"
	"testing"

	"uzek.local/control-plane/internal/companies"
)

// must adds an account and returns its ID and access token.
func (a *accountsAPI) must(token, email, rest string) (id, access string) {
	a.t.Helper()
	status, body := a.call(http.MethodPost, "/auth/users", token, `{"email":"`+email+`","password":"`+newPass+`"`+rest+`}`)
	if status != http.StatusCreated {
		a.t.Fatalf("adding %s: %d %v", email, status, body)
	}
	_, access, _ = a.login(email, newPass)
	return body["user"].(map[string]any)["id"].(string), access
}

func (a *accountsAPI) emails(token string) []string {
	a.t.Helper()
	status, body := a.call(http.MethodGet, "/auth/users", token, "")
	if status != http.StatusOK {
		a.t.Fatalf("list: %d %v", status, body)
	}
	var out []string
	for _, u := range body["users"].([]any) {
		out = append(out, strings.Split(u.(map[string]any)["email"].(string), "@")[0])
	}
	return out
}

func TestNewMemberHasNoComputersUntilGiven(t *testing.T) {
	settings := &memSettings{values: map[string]string{}}
	a := newAccountsAPI(t, settings)
	a.nodes["pc-1"], a.nodes["pc-2"] = companies.Main, companies.Main
	_, admin, _ := a.login("admin@test.local", adminPass)
	id, _ := a.must(admin, "ayse@x.com", "")

	uses := func(node string) bool {
		u, _ := a.users.Get(id)
		return u.MayUse(node, companies.Main)
	}
	if uses("pc-1") {
		t.Fatal("nobody gave this account a computer")
	}
	status, body := a.call(http.MethodPut, "/auth/users/"+id, admin, `{"role":"member","computers":["pc-2","pc-1","pc-1"]}`)
	if u, _ := body["user"].(map[string]any); status != http.StatusOK || len(u["computers"].([]any)) != 2 {
		t.Fatalf("giving computers: %d %v", status, body)
	}
	if !uses("pc-1") || !uses("pc-2") || uses("pc-3") {
		t.Fatal("the account uses other computers than it was given")
	}
	if len(a.changed) != 1 || a.changed[0].ID != id {
		t.Fatalf("change hook: %v", a.changed)
	}

	a = newAccountsAPI(t, settings) // restart
	if !uses("pc-1") || uses("pc-3") {
		t.Fatal("the rights did not survive a restart")
	}
	if err := a.users.ForgetComputer("pc-1"); err != nil || uses("pc-1") || !uses("pc-2") {
		t.Fatalf("after pc-1 was deleted: %v", err)
	}
	a.nodes["pc-1"] = companies.Main
	_, admin, _ = a.login("admin@test.local", adminPass)
	if status, body = a.call(http.MethodPut, "/auth/users/"+id, admin, `{"all_computers":true}`); status != http.StatusOK || !uses("pc-3") {
		t.Fatalf("all computers: %d %v", status, body)
	}
}

func TestNameAndCompanyOfAnAccountCanBeChanged(t *testing.T) {
	settings := &memSettings{values: map[string]string{}}
	a := newAccountsAPI(t, settings)
	beta, err := a.firms.Add("Beta", "")
	if err != nil {
		t.Fatal(err)
	}
	a.nodes["main-pc"], a.nodes["beta-pc"] = companies.Main, beta.ID
	_, admin, _ := a.login("admin@test.local", adminPass)
	bossID, boss := a.must(admin, "boss@beta.com", `,"role":"company_admin","company":"`+beta.ID+`"`)
	workerID, worker := a.must(boss, "worker@beta.com", `,"computers":["beta-pc"]`)
	secondID, second := a.must(admin, "second@x.com", `,"role":"admin"`)
	own, err := a.firms.SignUp("Can", companies.KindPersonal, "can@x.com")
	if err != nil {
		t.Fatal(err)
	}
	can, err := a.users.Add(NewAccount{Email: "can@x.com", Password: "some-password", Company: own.ID, Access: Access{Role: RoleCompanyAdmin}})
	if err != nil {
		t.Fatal(err)
	}
	in := func(company, more string) string { return `{"company":"` + company + `"` + more + `}` }

	for _, c := range []struct {
		what, id, token, body string
		status                int
		code                  string
	}{
		{"a name", workerID, boss, `{"name":"  Ayşe   Kaya "}`, 200, ""},
		{"a name that is too long", workerID, boss, `{"name":"` + strings.Repeat("x", 61) + `"}`, 400, "bad_name"},
		{"an admin's own name", secondID, second, `{"name":"Samet"}`, 200, ""},
		{"a company admin's own name", bossID, boss, `{"name":"Patron"}`, 200, ""},
		{"an admin's own company", secondID, second, in(beta.ID, `,"role":"member"`), 409, "own_account"},
		{"a member's own name", workerID, worker, `{"name":"Patron"}`, 403, "not_admin"},
		{"the name of the server's own account", userID("admin@test.local"), admin, `{"name":"x"}`, 409, "builtin_account"},
		{"another company, by a company's admin", workerID, boss, in(companies.Main, ""), 404, "company_not_found"},
		{"no such company", workerID, admin, in("nope", ""), 404, "company_not_found"},
		{"a server admin taking the role along", secondID, admin, in(beta.ID, ""), 400, "bad_role"},
		{"into the company of somebody who signed up", workerID, admin, in(own.ID, ""), 409, "signed_up"},
		{"out of the company of somebody who signed up", can.ID, admin, in(companies.Main, ""), 409, "signed_up"},
		{"the name of somebody who signed up", can.ID, admin, in(own.ID, `,"name":"Can"`), 200, ""},
		{"a computer of the old company", workerID, admin, in(companies.Main, `,"computers":["beta-pc"]`), 400, "bad_computer"},
	} {
		status, body := a.call(http.MethodPut, "/auth/users/"+c.id, c.token, c.body)
		if code, _ := body["code"].(string); status != c.status || code != c.code {
			t.Errorf("%s: %d %v, want %d %s", c.what, status, body, c.status, c.code)
		}
	}
	u, _ := a.users.Get(workerID)
	if u.Name != "Ayşe Kaya" || u.Company != beta.ID || !u.MayUse("beta-pc", beta.ID) {
		t.Fatalf("a new name must leave the rest alone: %+v", u)
	}

	// Without a word about access, the account keeps none of the old computers.
	if status, body := a.call(http.MethodPut, "/auth/users/"+workerID, admin, in(companies.Main, "")); status != 200 {
		t.Fatalf("moving: %d %v", status, body)
	}
	if status, body := a.call(http.MethodPut, "/auth/users/"+secondID, admin, in(beta.ID, `,"role":"company_admin","name":""`)); status != 200 {
		t.Fatalf("moving a server admin: %d %v", status, body)
	}
	a = newAccountsAPI(t, settings) // restart
	u, _ = a.users.Get(workerID)
	if u.Company != companies.Main || u.Role != RoleMember || u.AllComputers || len(u.Computers) != 0 || u.Name != "Ayşe Kaya" {
		t.Errorf("after moving: %+v", u)
	}
	u, _ = a.users.Get(secondID)
	if u.Company != beta.ID || u.Operator() || !u.Manages(beta.ID) || u.Manages(companies.Main) || u.Name != "second@x.com" {
		t.Errorf("the former server admin: %+v", u)
	}
}

func TestACompanyAdminStaysInTheirCompany(t *testing.T) {
	a := newAccountsAPI(t, &memSettings{values: map[string]string{}})
	beta, err := a.firms.Add("Beta", "")
	if err != nil {
		t.Fatal(err)
	}
	a.nodes["main-pc"], a.nodes["beta-pc"] = companies.Main, beta.ID
	_, admin, _ := a.login("admin@test.local", adminPass)
	mineID, _ := a.must(admin, "mine@x.com", "")
	bossID, boss := a.must(admin, "boss@beta.com", `,"role":"company_admin","company":"`+beta.ID+`"`)
	workerID, worker := a.must(boss, "worker@beta.com", `,"computers":["beta-pc"]`)

	if u, _ := a.users.Get(workerID); u.Company != beta.ID {
		t.Fatalf("the new account's company: %s", u.Company)
	}
	if got := a.emails(boss); !slices.Equal(got, []string{"boss", "worker"}) {
		t.Errorf("the company's admin sees %v", got)
	}
	if got := a.emails(worker); !slices.Equal(got, []string{"worker"}) {
		t.Errorf("a member sees %v", got)
	}
	if got := a.emails(admin); len(got) != 4 {
		t.Errorf("the server's admin sees %v", got)
	}

	for _, c := range []struct {
		what, method, path, token, body string
		status                          int
	}{
		{"account in another company", "POST", "", boss, `{"email":"a@x.com","password":"` + newPass + `","company":"main"}`, 404},
		{"account in no company", "POST", "", admin, `{"email":"a@x.com","password":"` + newPass + `","company":"nope"}`, 404},
		{"another company's computer", "POST", "", boss, `{"email":"a@x.com","password":"` + newPass + `","computers":["main-pc"]}`, 400},
		{"another company's computer, by the server's admin", "PUT", "/" + workerID, admin, `{"computers":["main-pc"]}`, 400},
		{"a server admin made by a company's", "POST", "", boss, `{"email":"a@x.com","password":"` + newPass + `","role":"admin"}`, 403},
		{"a server admin in a customer's company", "PUT", "/" + workerID, admin, `{"role":"admin"}`, 400},
		{"another company's account", "PUT", "/" + mineID, boss, `{"all_computers":true}`, 404},
		{"deleting another company's account", "DELETE", "/" + mineID, boss, ``, 404},
		{"one's own rights", "PUT", "/" + bossID, boss, `{"role":"member"}`, 409},
		{"a member adding", "POST", "", worker, `{"email":"a@x.com","password":"` + newPass + `"}`, 403},
		{"a member giving themselves more", "PUT", "/" + workerID, worker, `{"all_computers":true}`, 403},
	} {
		if status, body := a.call(c.method, "/auth/users"+c.path, c.token, c.body); status != c.status {
			t.Errorf("%s: %d %v, want %d", c.what, status, body, c.status)
		}
	}

	// An admin of the main company does not manage who runs the server.
	_, deputy := a.must(admin, "deputy@x.com", `,"role":"company_admin"`)
	secondID, _ := a.must(admin, "second@x.com", `,"role":"admin"`)
	if status, body := a.call("DELETE", "/auth/users/"+secondID, deputy, ""); status != 403 {
		t.Errorf("deleting the server's admin: %d %v", status, body)
	}
	boss2, _ := a.users.Get(bossID)
	if boss2.MayUse("main-pc", companies.Main) || !boss2.MayUse("beta-pc", beta.ID) || boss2.Manages(companies.Main) {
		t.Error("the company's admin reaches other computers than the company's")
	}
}

// A control plane from before companies reads accountsKey and lets everybody in
// it use every computer.
func TestAnOlderServerDoesNotWidenRights(t *testing.T) {
	settings := &memSettings{values: map[string]string{
		accountsKey: `[{"id":"u_old","email":"old@x.com","password_hash":"x","created_at":"2026-12-26T00:00:00Z"}]`,
	}}
	a := newAccountsAPI(t, settings)
	if old, ok := a.users.Get("u_old"); !ok || old.Role != RoleMember || !old.AllComputers || old.Company != companies.Main {
		t.Fatalf("an account from before companies: %+v", old)
	}
	beta, _ := a.firms.Add("Beta", "")
	_, admin, _ := a.login("admin@test.local", adminPass)
	a.must(admin, "all@x.com", `,"all_computers":true`)
	someID, _ := a.must(admin, "some@x.com", "")
	a.must(admin, "guest@x.com", `,"role":"meeting"`)
	a.must(admin, "beta@beta.com", `,"role":"company_admin","company":"`+beta.ID+`"`)
	a.must(admin, "beta-guest@beta.com", `,"role":"meeting","company":"`+beta.ID+`"`)

	in := func(row string) []string {
		var saved []savedAccount
		if err := json.Unmarshal([]byte(settings.values[row]), &saved); err != nil {
			t.Fatal(err)
		}
		var out []string
		for _, s := range saved {
			out = append(out, strings.Split(s.Email, "@")[0])
		}
		return out
	}
	check := func(row string, want ...string) {
		t.Helper()
		if got := in(row); !slices.Equal(got, want) {
			t.Errorf("%s holds %v, want %v", row, got, want)
		}
	}
	check(accountsKey, "all", "old")
	check(guestsKey, "guest")
	check(companyAccountsKey, "beta-guest", "beta", "some")

	if status, _ := a.call("PUT", "/auth/users/u_old", admin, `{"computers":[]}`); status != 200 {
		t.Fatal(status)
	}
	if status, _ := a.call("PUT", "/auth/users/"+someID, admin, `{"all_computers":true}`); status != 200 {
		t.Fatal(status)
	}
	check(accountsKey, "all", "some")
	check(companyAccountsKey, "beta-guest", "beta", "old")

	// Should an email be in two rows after a rollback, the narrower one counts.
	settings.values[accountsKey] = strings.Replace(settings.values[accountsKey], "all@x.com", "old@x.com", 1)
	a = newAccountsAPI(t, settings)
	if old, _ := a.users.Get("u_old"); old == nil || old.AllComputers {
		t.Fatalf("the wider account won: %+v", old)
	}
}

func TestAChangeOfKindEndsTheOldTokens(t *testing.T) {
	a := newAccountsAPI(t, &memSettings{values: map[string]string{}})
	_, admin, _ := a.login("admin@test.local", adminPass)
	id, _ := a.must(admin, "ali@x.com", `,"all_computers":true`)
	_, access, refresh := a.login("ali@x.com", newPass)
	if status, _ := a.call("PUT", "/auth/users/"+id, admin, `{"role":"meeting"}`); status != http.StatusOK {
		t.Fatal(status)
	}
	if status, _ := a.call("GET", "/auth/users", access, ""); status != http.StatusUnauthorized {
		t.Fatalf("a member's token of a guest: %d", status)
	}
	_, body := a.call("POST", "/auth/refresh", "", `{"refresh_token":"`+refresh+`"}`)
	renewed, _ := body["access_token"].(string)
	if status, _ := a.call("GET", "/auth/me", renewed, ""); status != http.StatusOK {
		t.Fatalf("the renewed token: %d", status)
	}
	if status, _ := a.call("GET", "/auth/users", renewed, ""); status != http.StatusForbidden {
		t.Fatalf("the renewed token reaches the accounts: %d", status)
	}
}

// Only its owner can show that an email is theirs. Who runs the server may
// vouch for it, somebody else's admin may not.
func TestAnAccountACompanyAdds(t *testing.T) {
	a := newAccountsAPI(t, &memSettings{values: map[string]string{}})
	beta, err := a.firms.Add("Beta", "")
	if err != nil {
		t.Fatal(err)
	}
	_, admin, _ := a.login("admin@test.local", adminPass)
	bossID, boss := a.must(admin, "boss@beta.com", `,"role":"company_admin","company":"`+beta.ID+`"`)
	workerID, _ := a.must(boss, "worker@beta.com", "")
	for id, unverified := range map[string]bool{bossID: false, workerID: true} {
		if u, _ := a.users.Get(id); u.Unverified != unverified {
			t.Errorf("%s: unverified %v", u.Email, u.Unverified)
		}
	}
}
