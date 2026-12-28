package auth

import (
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"regexp"
	"slices"
	"strings"
	"testing"
	"time"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/companies"
)

type signUpAPI struct {
	*accountsAPI
	settings *memSettings
	sent     []string // "to\nsubject\ntext"
	broken   bool     // the mail server is
}

func newSignUpAPI(t *testing.T, open, mail bool) *signUpAPI {
	t.Helper()
	settings := &memSettings{values: map[string]string{}}
	a := &signUpAPI{accountsAPI: newAccountsAPI(t, settings), settings: settings}
	o := SignUpOptions{
		Open: open, Companies: a.firms, Log: zap.NewNop().Sugar(),
		Added:   func(u *User) { a.added = append(a.added, u.ID) },
		Removed: func(u *User) { a.removed = append(a.removed, u.ID) },
	}
	if mail {
		o.Mail = func(_ context.Context, to, subject, text string) error {
			if a.broken {
				return errors.New("connection refused")
			}
			a.sent = append(a.sent, to+"\n"+subject+"\n"+text)
			return nil
		}
	}
	RegisterSignUpRoutes(a.router.Group("/api/v1"), a.m, a.users, o)
	return a
}

// form is a filled-in form with some fields changed.
func form(changes ...string) string {
	f := map[string]string{"kind": "personal", "name": "Ayşe Yılmaz", "email": "ayse@example.com", "password": newPass}
	for i := 0; i < len(changes); i += 2 {
		f[changes[i]] = changes[i+1]
	}
	b, _ := json.Marshal(f)
	return string(b)
}

func (a *signUpAPI) signUp(changes ...string) (int, map[string]any) {
	a.t.Helper()
	return a.call(http.MethodPost, "/auth/signup", "", form(changes...))
}

func (a *signUpAPI) verify(id any, code string) (int, map[string]any) {
	a.t.Helper()
	b, _ := json.Marshal(map[string]any{"id": id, "code": code})
	return a.call(http.MethodPost, "/auth/signup/verify", "", string(b))
}

var sixDigits = regexp.MustCompile(`\b\d{6}\b`)

func TestSignUpWithoutMail(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	if _, body := a.call(http.MethodGet, "/auth/signup", "", ""); body["open"] != true || body["verify"] != false {
		t.Fatalf("state: %v", body)
	}
	status, body := a.signUp("phone", "0532 000 00 00")
	if status != http.StatusCreated || body["access_token"] == "" {
		t.Fatalf("sign up: %d %v", status, body)
	}
	u := body["user"].(map[string]any)
	if u["role"] != RoleCompanyAdmin || u["unverified"] != true || u["phone"] != "0532 000 00 00" || u["name"] != "Ayşe Yılmaz" {
		t.Errorf("account: %v", u)
	}
	firm, _ := a.firms.Get(u["company"].(string))
	if firm.ID == companies.Main || firm.Kind != companies.KindPersonal || !firm.SignedUp || firm.Name != "Ayşe Yılmaz" {
		t.Errorf("company: %+v", firm)
	}
	if len(a.added) != 1 {
		t.Errorf("Added was called %d times", len(a.added))
	}
	if status, _, _ := a.login("ayse@example.com", newPass); status != http.StatusOK {
		t.Errorf("sign in: %d", status)
	}
	if status, body := a.signUp(); status != http.StatusConflict || body["code"] != "email_taken" {
		t.Errorf("same email again: %d %v", status, body)
	}
	// A control plane from before companies must not know the account.
	if strings.Contains(a.settings.values[accountsKey], "ayse@") || !strings.Contains(a.settings.values[companyAccountsKey], "ayse@") {
		t.Error("saved in the wrong row")
	}
	// It survives a restart, with what it was told.
	b := newAccountsAPI(t, a.settings)
	again, ok := b.users.Get(u["id"].(string))
	if !ok || !again.Unverified || again.Phone != "0532 000 00 00" {
		t.Errorf("after a restart: %+v", again)
	}
}

func TestSignUpAsACompany(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	for _, name := range []string{"", "   "} {
		if status, body := a.signUp("kind", "company", "company", name); status != http.StatusBadRequest || body["code"] != "company_required" {
			t.Errorf("company %q: %d %v", name, status, body)
		}
	}
	if status, body := a.signUp("kind", "company", "company", "  Örnek   A.Ş. "); status != http.StatusCreated {
		t.Fatalf("sign up: %d %v", status, body)
	}
	// Somebody else's company may have the same name, and is another one.
	if status, body := a.signUp("kind", "company", "company", "Örnek A.Ş.", "email", "ali@example.com"); status != http.StatusCreated {
		t.Fatalf("same name: %d %v", status, body)
	}
	ids := map[string]bool{}
	for _, c := range a.firms.List() {
		if c.Name == "Örnek A.Ş." && c.Kind == companies.KindCompany {
			ids[c.ID] = true
		}
	}
	if len(ids) != 2 {
		t.Errorf("companies: %v", a.firms.List())
	}
	// Nor can it be used to block a name the server's admin wants.
	if _, err := a.firms.Add("Örnek A.Ş.", "admin"); err != nil {
		t.Errorf("the admin's own company of that name: %v", err)
	}
}

func TestSignUpChecksTheForm(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	for _, c := range []struct{ field, value, code string }{
		{"kind", "", "bad_kind"},
		{"kind", "admin", "bad_kind"},
		{"name", " ", "name_required"},
		{"name", strings.Repeat("a", 61), "bad_name"},
		{"email", "", "invalid_email"},
		{"email", "ayse", "invalid_email"},
		{"email", "Ayşe <ayse@example.com>", "invalid_email"},
		{"password", "short", "bad_password"},
		{"phone", "call me", "bad_phone"},
	} {
		if status, body := a.signUp(c.field, c.value); status != http.StatusBadRequest || body["code"] != c.code {
			t.Errorf("%s = %q: %d %v, want %s", c.field, c.value, status, body, c.code)
		}
	}
	if status, body := a.signUp("kind", "company", "company", strings.Repeat("a", 121)); status != http.StatusBadRequest || body["code"] != "bad_company" {
		t.Errorf("long company name: %d %v", status, body)
	}
	if n := len(a.firms.List()); n != 1 {
		t.Errorf("%d companies, want only the main one", n)
	}
}

func TestSignUpWithMail(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	status, body := a.signUp()
	if status != http.StatusAccepted || body["access_token"] != nil || len(a.sent) != 1 {
		t.Fatalf("sign up: %d %v, %d mails", status, body, len(a.sent))
	}
	if !strings.HasPrefix(a.sent[0], "ayse@example.com\n") {
		t.Errorf("mail: %s", a.sent[0])
	}
	if a.users.Taken("ayse@example.com") {
		t.Fatal("there is an account before the code")
	}
	code := sixDigits.FindString(a.sent[0])
	if status, body := a.verify(body["id"], "00000x"); status != http.StatusBadRequest || body["code"] != "bad_code" {
		t.Errorf("wrong code: %d %v", status, body)
	}
	id := body["id"]
	status, body = a.verify(id, " "+code[:3]+" "+code[3:])
	if status != http.StatusCreated || body["access_token"] == nil || body["user"].(map[string]any)["unverified"] != nil {
		t.Fatalf("verify: %d %v", status, body)
	}
	if status, _ := a.verify(id, code); status != http.StatusGone {
		t.Errorf("the code worked twice: %d", status)
	}
}

func TestSignUpHidesWhoHasAnAccount(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	status, body := a.signUp("email", "admin@test.local")
	if status != http.StatusAccepted || body["id"] == nil {
		t.Fatalf("an email with an account: %d %v", status, body)
	}
	if len(a.sent) != 1 || !strings.Contains(a.sent[0], "zaten") || sixDigits.MatchString(a.sent[0]) {
		t.Errorf("mail: %v", a.sent)
	}
	// An empty code must not fit the empty one kept for it either.
	for _, code := range []string{" ", "000000"} {
		if status, body := a.verify(body["id"], code); status != http.StatusBadRequest {
			t.Errorf("code %q: %d %v", code, status, body)
		}
	}
	if _, _, refresh := a.login("admin@test.local", adminPass); refresh == "" {
		t.Error("the account's password changed")
	}
}

func TestSignUpCodeCannotBeGuessed(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	_, body := a.signUp()
	code := sixDigits.FindString(a.sent[0])
	for i := 1; i <= codeTries; i++ {
		status, _ := a.verify(body["id"], "wrong")
		if want := map[bool]int{true: http.StatusGone, false: http.StatusBadRequest}[i == codeTries]; status != want {
			t.Errorf("try %d: %d, want %d", i, status, want)
		}
	}
	if status, _ := a.verify(body["id"], code); status != http.StatusGone {
		t.Errorf("the right code after too many wrong ones: %d", status)
	}
	// More codes for the same email are limited too.
	for i := 2; i <= signUpsPerEmail; i++ {
		if status, body := a.signUp(); status != http.StatusAccepted {
			t.Fatalf("sign-up %d: %d %v", i, status, body)
		}
	}
	if status, body := a.signUp(); status != http.StatusTooManyRequests || body["code"] != "too_many_codes" {
		t.Errorf("one too many: %d %v", status, body)
	}
}

func TestSignUpsPerAddressAreLimited(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	for i := 0; i < signUpsPerAddress; i++ {
		a.signUp("password", "short")
	}
	if status, body := a.signUp(); status != http.StatusTooManyRequests || body["code"] != "too_many_signups" {
		t.Errorf("one too many: %d %v", status, body)
	}
}

func TestSignUpWhenTheMailServerIsDown(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	a.broken = true
	if status, body := a.signUp(); status != http.StatusBadGateway || body["code"] != "mail_failed" {
		t.Errorf("%d %v", status, body)
	}
}

func TestSignUpIsClosed(t *testing.T) {
	a := newSignUpAPI(t, false, false)
	if _, body := a.call(http.MethodGet, "/auth/signup", "", ""); body["open"] != false {
		t.Errorf("state: %v", body)
	}
	if status, body := a.signUp(); status != http.StatusForbidden || body["code"] != "signup_closed" {
		t.Errorf("%d %v", status, body)
	}
}

func TestSignUpThatCannotBeSavedLeavesNothing(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	a.settings.fail = true
	if status, _ := a.signUp(); status != http.StatusInternalServerError {
		t.Errorf("status %d", status)
	}
	if a.users.Taken("ayse@example.com") || len(a.firms.List()) != 1 {
		t.Error("something was left over")
	}
}

func TestAccountsOfAFullCompany(t *testing.T) {
	a := newSignUpAPI(t, true, false)
	_, body := a.signUp()
	token := body["access_token"].(string)
	add := func(token, email string) (int, map[string]any) {
		return a.call(http.MethodPost, "/auth/users", token, `{"email":"`+email+`","password":"`+newPass+`"}`)
	}
	if status, body := add(token, "second@example.com"); status != http.StatusCreated {
		t.Fatalf("second account: %d %v", status, body)
	}
	if status, body := add(token, "third@example.com"); status != http.StatusConflict || body["code"] != "too_many_accounts" {
		t.Errorf("third account: %d %v", status, body)
	}
	_, admin, _ := a.login("admin@test.local", adminPass)
	for _, email := range []string{"x@example.com", "y@example.com", "z@example.com"} {
		if status, body := add(admin, email); status != http.StatusCreated {
			t.Errorf("the main company: %d %v", status, body)
		}
	}
}

func TestPendingSignUpsExpire(t *testing.T) {
	w := newWaiting()
	p := &pending{user: &User{}, code: "123456"}
	id, err := w.keep(p)
	if err != nil {
		t.Fatal(err)
	}
	p.expires = time.Now().Add(-time.Second)
	if _, known := w.take(id, "123456"); known {
		t.Error("an old code still works")
	}
}

// Somebody else's account with one's email must not keep one from signing up,
// and one has to know whose it is before using it.
func TestTheOwnerOfAnEmailTakesItBack(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	firm, err := a.firms.SignUp("Kötü", companies.KindPersonal, "kotu@example.com")
	if err != nil {
		t.Fatal(err)
	}
	add := func(email, by string) *User {
		u, err := a.users.Add(NewAccount{Email: email, Password: otherPass, Company: firm.ID, CreatedBy: by, Unverified: true})
		if err != nil {
			t.Fatal(err)
		}
		return u
	}
	squatted := add("ayse@example.com", "kotu@example.com")
	_, body := a.signUp()
	if len(a.sent) != 1 || !strings.Contains(a.sent[0], "kotu@example.com") {
		t.Fatalf("mail: %v", a.sent)
	}
	status, body := a.verify(body["id"], sixDigits.FindString(a.sent[0]))
	if status != http.StatusCreated || body["user"].(map[string]any)["company"] == firm.ID {
		t.Fatalf("verify: %d %v", status, body)
	}
	if _, ok := a.users.Get(squatted.ID); ok || !slices.Equal(a.removed, []string{squatted.ID}) {
		t.Errorf("the other account is still there; removed %v", a.removed)
	}
	if status, _, _ := a.login("ayse@example.com", otherPass); status != http.StatusUnauthorized {
		t.Errorf("the other password works: %d", status)
	}

	// An account its owner made, or has proved, is not replaced.
	add("own@example.com", "")
	if _, body = a.signUp("email", "own@example.com"); sixDigits.MatchString(a.sent[1]) {
		t.Errorf("a code for an account somebody signed up for: %v", body)
	}
}

// Whoever signs up chooses the name and whose email it goes to.
func TestMailsRepeatNothingAStrangerTyped(t *testing.T) {
	a := newSignUpAPI(t, true, true)
	a.signUp("name", "Ödül: https://kotu.example")
	if len(a.sent) != 1 || strings.Contains(a.sent[0], "kotu") {
		t.Errorf("mail: %v", a.sent)
	}
}
