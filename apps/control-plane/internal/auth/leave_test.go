package auth

import (
	"net/http"
	"slices"
	"strings"
	"testing"

	"uzek.local/control-plane/internal/companies"
)

// firm adds a company of somebody who signed up, with its admin.
func (a *passwordAPI) firm(email string) *User {
	a.t.Helper()
	firm, err := a.firms.SignUp("Örnek", companies.KindCompany, email)
	if err != nil {
		a.t.Fatal(err)
	}
	return a.account(email, firm.ID, RoleCompanyAdmin)
}

func (a *passwordAPI) account(email, company, role string) *User {
	a.t.Helper()
	u, err := a.users.Add(NewAccount{Email: email, Password: newPass, Company: company, Access: Access{Role: role}})
	if err != nil {
		a.t.Fatal(err)
	}
	return u
}

func (a *passwordAPI) leave(token, password, code string) (int, map[string]any) {
	a.t.Helper()
	return a.browser("192.0.2.9").do(http.MethodPost, "/auth/account/delete", token, map[string]string{"password": password, "code": code})
}

func (a *passwordAPI) leaving(token string) map[string]any {
	a.t.Helper()
	status, body := a.call(http.MethodGet, "/auth/account", token, "")
	if status != http.StatusOK {
		a.t.Fatalf("GET /auth/account: %d %v", status, body)
	}
	return body
}

func TestWhoSignedUpDeletesTheirOwnAccount(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	status, body := a.signUp()
	if status != http.StatusCreated {
		t.Fatalf("sign up: %d %v", status, body)
	}
	token := body["access_token"].(string)
	id := body["user"].(map[string]any)["id"].(string)
	company := body["user"].(map[string]any)["company"].(string)
	a.nodes["pc-1"], a.nodes["pc-2"], a.nodes["other"] = company, company, companies.Main

	status, body = a.call(http.MethodGet, "/auth/account", token, "")
	if status != http.StatusOK || body["deletable"] != true || body["last"] != true || body["computers"] != 2.0 {
		t.Fatalf("what deleting would do: %d %v", status, body)
	}
	del := func(password string) (int, map[string]any) {
		return a.call(http.MethodPost, "/auth/account/delete", token, `{"password":"`+password+`"}`)
	}
	// The panel somebody left open is not enough.
	if status, body = del("wrong-password"); status != http.StatusForbidden || body["code"] != "wrong_password" {
		t.Errorf("with a wrong password: %d %v", status, body)
	}
	if _, ok := a.users.Get(id); !ok || len(a.removed) != 0 {
		t.Fatal("deleted with a wrong password")
	}
	if status, body = del(newPass); status != http.StatusOK {
		t.Fatalf("delete: %d %v", status, body)
	}
	if _, ok := a.users.Get(id); ok || !slices.Equal(a.removed, []string{id}) {
		t.Errorf("still there, or nothing was told: %v", a.removed)
	}
	if strings.Contains(a.settings.values[companyAccountsKey], "ayse@") {
		t.Error("still saved")
	}
	if status, _ = a.call(http.MethodGet, "/auth/account", token, ""); status != http.StatusUnauthorized {
		t.Errorf("the token afterwards: %d", status)
	}
	if status, _, _ := a.login("ayse@example.com", newPass); status != http.StatusUnauthorized {
		t.Errorf("sign in afterwards: %d", status)
	}
	// The email is free again.
	if status, body = a.signUp(); status != http.StatusCreated {
		t.Errorf("sign up again: %d %v", status, body)
	}
}

func TestWhoCannotDeleteTheirAccount(t *testing.T) {
	a := newPasswordAPI(t, true)
	refused := func(token, code string) {
		t.Helper()
		if body := a.leaving(token); body["deletable"] != false || body["reason"] != code {
			t.Errorf("GET: %v, want %s", body, code)
		}
		if _, body := a.leave(token, newPass, ""); body["code"] != code {
			t.Errorf("delete: %v, want %s", body, code)
		}
	}
	_, operator, _ := a.login("admin@test.local", adminPass)
	refused(operator, "builtin_account")

	// The accounts of the companies the server's admin made are theirs to manage.
	made, err := a.firms.Add("Beta", "admin@test.local")
	if err != nil {
		t.Fatal(err)
	}
	for _, u := range []*User{a.account("worker@example.com", companies.Main, RoleMember), a.account("boss@example.com", made.ID, RoleCompanyAdmin)} {
		token, _ := a.session(u.Email, newPass)
		refused(token, "not_member")
	}

	admin := a.firm("ayse@example.com")
	worker := a.account("can@example.com", admin.Company, RoleMember)
	adminToken, _ := a.session(admin.Email, newPass)
	workerToken, _ := a.session(worker.Email, newPass)
	// The only admin of others stays.
	refused(adminToken, "last_admin")
	if len(a.removed) != 0 || a.users.in(admin.Company) != 2 {
		t.Fatalf("deleted: %v", a.removed)
	}
	// A second admin lets the first one go, and is then alone.
	second := a.account("ece@example.com", admin.Company, RoleCompanyAdmin)
	secondToken, _ := a.session(second.Email, newPass)
	if body := a.leaving(adminToken); body["deletable"] != true || body["last"] != false || body["computers"] != nil {
		t.Errorf("with two admins: %v", body)
	}
	if status, body := a.leave(adminToken, newPass, ""); status != http.StatusOK {
		t.Fatalf("the first admin: %d %v", status, body)
	}
	refused(secondToken, "last_admin")
	if status, body := a.leave(workerToken, newPass, ""); status != http.StatusOK {
		t.Fatalf("a member: %d %v", status, body)
	}
	if body := a.leaving(secondToken); body["deletable"] != true || body["last"] != true {
		t.Errorf("the one who is left: %v", body)
	}
}

func TestDeletingAnAccountWithASecondStep(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.firm("ayse@example.com")
	token, _ := a.session(u.Email, newPass)
	_, recovery := a.turnOn(token, newPass)
	a.mail() // about turning it on

	if status, body := a.leave(token, newPass, ""); status != http.StatusBadRequest || body["code"] != "code_required" {
		t.Errorf("without a code: %d %v", status, body)
	}
	if status, body := a.leave(token, newPass, "000000"); status != http.StatusBadRequest || body["code"] != "bad_code" {
		t.Errorf("with a wrong code: %d %v", status, body)
	}
	if status, body := a.leave(token, "wrong-password", recovery[0]); status != http.StatusForbidden {
		t.Errorf("with a wrong password: %d %v", status, body)
	}
	if _, ok := a.users.Get(u.ID); !ok {
		t.Fatal("deleted")
	}
	if status, body := a.leave(token, newPass, recovery[0]); status != http.StatusOK {
		t.Fatalf("delete: %d %v", status, body)
	}
	if strings.Contains(a.settings.values[twoFactorKey], u.ID) {
		t.Error("the second step is still saved")
	}
	if mail := a.mail(); !strings.HasPrefix(mail, u.Email+"\nUzak Ekran hesabınız silindi") {
		t.Errorf("mail: %s", mail)
	}
}
