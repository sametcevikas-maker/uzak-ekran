package auth

import (
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"regexp"
	"strings"
	"testing"
	"time"

	"go.uber.org/zap"
)

type passwordAPI struct {
	*accountsAPI
	settings *memSettings
	sent     chan string // "to\nsubject\ntext"
	changed  []string
}

const (
	otherPass = "another-password"
	// refusedEmail is one the mail server takes nothing for.
	refusedEmail = "refused@example.com"
)

// resetCode is the one in a mail about a new password.
var resetCode = regexp.MustCompile(`\b\d{8}\b`)

func newPasswordAPI(t *testing.T, mail bool) *passwordAPI {
	t.Helper()
	settings := &memSettings{values: map[string]string{}}
	a := &passwordAPI{accountsAPI: newAccountsAPI(t, settings), settings: settings, sent: make(chan string, 20)}
	o := PasswordOptions{Changed: func(user string) { a.changed = append(a.changed, user) }, Log: zap.NewNop().Sugar()}
	if mail {
		o.Mail = func(_ context.Context, to, subject, text string) error {
			if to == refusedEmail {
				return errors.New("connection refused")
			}
			a.sent <- to + "\n" + subject + "\n" + text
			return nil
		}
	}
	RegisterPasswordRoutes(a.router.Group("/api/v1"), a.m, a.users, o)
	a.send = o.Mail
	return a
}

func (a *passwordAPI) member(email string) *User {
	a.t.Helper()
	u, err := a.users.Add(NewAccount{Email: email, Password: newPass, Name: "Ayşe Yılmaz", Unverified: true})
	if err != nil {
		a.t.Fatal(err)
	}
	return u
}

func (a *passwordAPI) mail() string {
	a.t.Helper()
	select {
	case m := <-a.sent:
		return m
	case <-time.After(5 * time.Second):
		a.t.Fatal("no mail")
		return ""
	}
}

func (a *passwordAPI) noMail() {
	a.t.Helper()
	select {
	case m := <-a.sent:
		a.t.Fatalf("a mail nobody should get: %s", m)
	case <-time.After(50 * time.Millisecond):
	}
}

func (a *passwordAPI) forgot(email string) (int, map[string]any) {
	a.t.Helper()
	b, _ := json.Marshal(map[string]string{"email": email})
	return a.call(http.MethodPost, "/auth/password/forgot", "", string(b))
}

func (a *passwordAPI) reset(id any, code, password string) (int, map[string]any) {
	a.t.Helper()
	b, _ := json.Marshal(map[string]any{"id": id, "code": code, "password": password})
	return a.call(http.MethodPost, "/auth/password/reset", "", string(b))
}

func (a *passwordAPI) change(token, current, password string) (int, map[string]any) {
	a.t.Helper()
	b, _ := json.Marshal(map[string]string{"current": current, "password": password})
	return a.call(http.MethodPut, "/auth/password", token, string(b))
}

// session signs in and returns the tokens.
func (a *passwordAPI) session(email, password string) (access, refresh string) {
	a.t.Helper()
	status, access, refresh := a.login(email, password)
	if status != http.StatusOK {
		a.t.Fatalf("sign in: %d", status)
	}
	return access, refresh
}

// alive reports whether an access and a refresh token are accepted.
func (a *passwordAPI) alive(access, refresh string) (bool, bool) {
	a.t.Helper()
	me, _ := a.call(http.MethodGet, "/auth/me", access, "")
	b, _ := json.Marshal(map[string]string{"refresh_token": refresh})
	again, _ := a.call(http.MethodPost, "/auth/refresh", "", string(b))
	return me == http.StatusOK, again == http.StatusOK
}

func TestForgottenPassword(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.member("ayse@example.com")
	access, refresh := a.session(u.Email, newPass)

	status, body := a.forgot(" Ayse@Example.com ")
	if status != http.StatusAccepted || body["id"] == "" {
		t.Fatalf("forgot: %d %v", status, body)
	}
	mail := a.mail()
	code := resetCode.FindString(mail)
	if !strings.HasPrefix(mail, u.Email+"\n") || code == "" || strings.Contains(mail, "Ayşe") {
		t.Fatalf("mail: %s", mail)
	}
	// Asking changes nothing.
	if me, again := a.alive(access, refresh); !me || !again {
		t.Fatal("signed out by the request alone")
	}

	wrong := "000000"
	if code == wrong {
		wrong = "000001"
	}
	if status, body := a.reset(body["id"], wrong, otherPass); status != http.StatusBadRequest || body["code"] != "bad_code" {
		t.Errorf("wrong code: %d %v", status, body)
	}
	// A password that is refused does not use the code up.
	if status, body := a.reset(body["id"], code, "short"); status != http.StatusBadRequest || body["code"] != "bad_password" {
		t.Errorf("short password: %d %v", status, body)
	}
	status, answer := a.reset(body["id"], code[:3]+" "+code[3:], otherPass)
	if status != http.StatusOK || answer["access_token"] == "" {
		t.Fatalf("reset: %d %v", status, answer)
	}
	if answer["user"].(map[string]any)["unverified"] != nil {
		t.Error("still unverified, though the code came by mail")
	}
	if len(a.changed) != 1 || a.changed[0] != u.ID {
		t.Errorf("Changed: %v", a.changed)
	}
	if mail := a.mail(); !strings.HasPrefix(mail, u.Email+"\n") || resetCode.MatchString(mail) {
		t.Errorf("notice: %s", mail)
	}
	// The sessions from before are over, the new one is not.
	if me, again := a.alive(access, refresh); me || again {
		t.Errorf("old tokens: access %v, refresh %v", me, again)
	}
	if me, again := a.alive(answer["access_token"].(string), answer["refresh_token"].(string)); !me || !again {
		t.Errorf("new tokens: access %v, refresh %v", me, again)
	}
	if status, _, _ := a.login(u.Email, newPass); status != http.StatusUnauthorized {
		t.Errorf("old password: %d", status)
	}
	if status, _, _ := a.login(u.Email, otherPass); status != http.StatusOK {
		t.Errorf("new password: %d", status)
	}
	// The code works once.
	if status, body := a.reset(body["id"], code, newPass); status != http.StatusGone || body["code"] != "code_expired" {
		t.Errorf("again: %d %v", status, body)
	}
	// After a restart too.
	b := newAccountsAPI(t, a.settings)
	b.m = a.m
	b.m.SetUsers(b.users)
	if _, err := b.m.ValidateToken(access); err == nil {
		t.Error("a restart brought the old session back")
	}
	if _, err := b.m.ValidateToken(answer["access_token"].(string)); err != nil {
		t.Errorf("a restart ended the new session: %v", err)
	}
}

func TestForgottenPasswordTellsStrangersNothing(t *testing.T) {
	a := newPasswordAPI(t, true)
	a.member(refusedEmail)
	_, known := a.forgot(refusedEmail)
	status, unknown := a.forgot("nobody@example.com")
	if status != http.StatusAccepted || len(known) != len(unknown) || known["expires_in"] != unknown["expires_in"] {
		t.Errorf("answers differ: %v, %v", known, unknown)
	}
	a.noMail()
	for i := 1; i < codeTries; i++ {
		if status, body := a.reset(unknown["id"], "123456", otherPass); status != http.StatusBadRequest || body["code"] != "bad_code" {
			t.Fatalf("try %d: %d %v", i, status, body)
		}
	}
	if status, _ := a.reset(unknown["id"], "123456", otherPass); status != http.StatusGone {
		t.Errorf("last try: %d", status)
	}

	// The owner of an account from the server's settings learns why it will not do.
	if status, _ := a.forgot("admin@test.local"); status != http.StatusAccepted {
		t.Errorf("builtin: %d", status)
	}
	if mail := a.mail(); resetCode.MatchString(mail) {
		t.Errorf("a code for a builtin account: %s", mail)
	}
	if status, body := a.forgot("ayse"); status != http.StatusBadRequest || body["code"] != "invalid_email" {
		t.Errorf("no email: %d %v", status, body)
	}
}

func TestForgottenPasswordLimits(t *testing.T) {
	a := newPasswordAPI(t, true)
	for i := 0; i < resetsPerEmail; i++ {
		if status, _ := a.forgot("nobody@example.com"); status != http.StatusAccepted {
			t.Fatalf("request %d: %d", i, status)
		}
	}
	if status, body := a.forgot("nobody@example.com"); status != http.StatusTooManyRequests || body["code"] != "too_many_resets" {
		t.Errorf("one email too often: %d %v", status, body)
	}
	for i := resetsPerEmail; i < resetsPerAddress; i++ {
		if status, _ := a.forgot(string(rune('a'+i)) + "@example.com"); status != http.StatusAccepted {
			t.Fatalf("request %d: %d", i, status)
		}
	}
	if status, _ := a.forgot("z@example.com"); status != http.StatusTooManyRequests {
		t.Errorf("one address too often: %d", status)
	}
}

func TestForgottenPasswordNeedsMail(t *testing.T) {
	a := newPasswordAPI(t, false)
	a.member("ayse@example.com")
	if status, body := a.forgot("ayse@example.com"); status != http.StatusForbidden || body["code"] != "reset_closed" {
		t.Errorf("forgot: %d %v", status, body)
	}
}

func TestDeletedAccountIsNotReset(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.member("ayse@example.com")
	_, body := a.forgot(u.Email)
	code := resetCode.FindString(a.mail())
	if err := a.users.Remove(u.ID); err != nil {
		t.Fatal(err)
	}
	// Even when the email has an account again.
	a.member("ayse@example.com")
	if status, answer := a.reset(body["id"], code, otherPass); status != http.StatusGone {
		t.Errorf("reset: %d %v", status, answer)
	}
}

func TestChangeOwnPassword(t *testing.T) {
	a := newPasswordAPI(t, false) // needs no mail
	u := a.member("ayse@example.com")
	access, refresh := a.session(u.Email, newPass)
	elsewhere, elsewhereRefresh := a.session(u.Email, newPass)

	if status, body := a.change("", newPass, otherPass); status != http.StatusUnauthorized {
		t.Errorf("signed out: %d %v", status, body)
	}
	if status, body := a.change(access, "not-the-password", otherPass); status != http.StatusForbidden || body["code"] != "wrong_password" {
		t.Errorf("wrong password: %d %v", status, body)
	}
	if status, body := a.change(access, newPass, strings.Repeat("a", 73)); status != http.StatusBadRequest || body["code"] != "bad_password" {
		t.Errorf("long password: %d %v", status, body)
	}
	status, answer := a.change(access, newPass, otherPass)
	if status != http.StatusOK {
		t.Fatalf("change: %d %v", status, answer)
	}
	// Nobody has shown that the email is theirs.
	if answer["user"].(map[string]any)["unverified"] != true {
		t.Error("verified by a password")
	}
	for name, pair := range map[string][2]string{"here": {access, refresh}, "elsewhere": {elsewhere, elsewhereRefresh}} {
		if me, again := a.alive(pair[0], pair[1]); me || again {
			t.Errorf("old tokens %s: access %v, refresh %v", name, me, again)
		}
	}
	if me, again := a.alive(answer["access_token"].(string), answer["refresh_token"].(string)); !me || !again {
		t.Errorf("new tokens: access %v, refresh %v", me, again)
	}

	token := answer["access_token"].(string)
	for i := 0; i < 5; i++ {
		a.change(token, newPass, "third-password")
	}
	if status, body := a.change(token, otherPass, "third-password"); status != http.StatusTooManyRequests || body["code"] != "too_many_tries" {
		t.Errorf("after five wrong ones: %d %v", status, body)
	}
}

func TestBuiltinPasswordStays(t *testing.T) {
	a := newPasswordAPI(t, true)
	access, _ := a.session("admin@test.local", adminPass)
	if status, body := a.change(access, adminPass, otherPass); status != http.StatusConflict || body["code"] != "builtin_account" {
		t.Errorf("change: %d %v", status, body)
	}
}

func TestPasswordThatCannotBeSaved(t *testing.T) {
	a := newPasswordAPI(t, false)
	u := a.member("ayse@example.com")
	access, _ := a.session(u.Email, newPass)
	a.settings.fail = true
	if status, body := a.change(access, newPass, otherPass); status != http.StatusInternalServerError || body["code"] != "storage" {
		t.Errorf("change: %d %v", status, body)
	}
	a.settings.fail = false
	if me, _ := a.alive(access, ""); !me || len(a.changed) != 0 {
		t.Error("signed out though nothing changed")
	}
	if status, _, _ := a.login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("old password: %d", status)
	}
}

// Whose account it is has to be known before a new password makes it one's own.
func TestTheMailSaysWhoAddedAnAccount(t *testing.T) {
	a := newPasswordAPI(t, true)
	if _, err := a.users.Add(NewAccount{
		Email: "ayse@example.com", Password: newPass, Name: "https://kotu.example", CreatedBy: "patron@example.com", Unverified: true,
	}); err != nil {
		t.Fatal(err)
	}
	a.forgot("ayse@example.com")
	if m := a.mail(); !strings.Contains(m, "patron@example.com") || strings.Contains(m, "kotu.example") {
		t.Errorf("mail: %s", m)
	}
}
