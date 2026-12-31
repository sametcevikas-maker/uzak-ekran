package auth

import (
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"go.uber.org/zap"
)

// browser is somebody at an address of their own who keeps cookies.
type browser struct {
	a       *passwordAPI
	address string
	cookies map[string]string
}

func (a *passwordAPI) browser(address string) *browser {
	return &browser{a: a, address: address, cookies: map[string]string{}}
}

func (b *browser) do(method, path, token string, body any) (int, map[string]any) {
	b.a.t.Helper()
	raw, _ := json.Marshal(body)
	req := httptest.NewRequest(method, "/api/v1"+path, strings.NewReader(string(raw)))
	req.RemoteAddr = b.address + ":1000"
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	for name, value := range b.cookies {
		req.AddCookie(&http.Cookie{Name: name, Value: value})
	}
	w := httptest.NewRecorder()
	b.a.router.ServeHTTP(w, req)
	for _, c := range w.Result().Cookies() {
		if !c.HttpOnly || c.SameSite != http.SameSiteStrictMode || c.Path != "/api" {
			b.a.t.Errorf("cookie %+v", c)
		}
		b.cookies[c.Name] = c.Value
	}
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w.Code, out
}

func (b *browser) login(email, password string) (int, map[string]any) {
	b.a.t.Helper()
	return b.do(http.MethodPost, "/auth/login", "", map[string]string{"email": email, "password": password})
}

func (b *browser) code(ticket any, code string) (int, map[string]any) {
	b.a.t.Helper()
	return b.do(http.MethodPost, "/auth/login/code", "", map[string]any{"ticket": ticket, "code": code})
}

// owner adds an account whose email is known to be theirs.
func (a *passwordAPI) owner(email string) *User {
	a.t.Helper()
	u, err := a.users.Add(NewAccount{Email: email, Password: newPass})
	if err != nil {
		a.t.Fatal(err)
	}
	return u
}

func TestManyAddressesGuessingOnePassword(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	home, phone := a.browser("192.0.2.1"), a.browser("192.0.2.2")
	if status, _ := home.login(u.Email, newPass); status != http.StatusOK || len(home.cookies) != 1 {
		t.Fatalf("sign in: %d %v", status, home.cookies)
	}
	// Signed in before devices were told apart: the next refresh does it.
	_, refresh := a.session(u.Email, newPass)
	if status, _ := phone.do(http.MethodPost, "/auth/refresh", "", map[string]string{"refresh_token": refresh}); status != http.StatusOK || len(phone.cookies) != 1 {
		t.Fatalf("refresh: %d %v", status, phone.cookies)
	}

	for i := range triesPerDay {
		if status, body := a.browser(fmt.Sprintf("198.51.100.%d", i+1)).login(u.Email, "wrong"); status != http.StatusUnauthorized {
			t.Fatalf("try %d: %d %v", i, status, body)
		}
	}
	stranger := a.browser("203.0.113.1")
	if status, body := stranger.login(u.Email, newPass); status != http.StatusTooManyRequests || body["code"] != "too_many_today" {
		t.Errorf("one more address: %d %v", status, body)
	}
	if mail := a.mail(); !strings.HasPrefix(mail, u.Email+"\n") || !strings.Contains(mail, "yanlış şifre") {
		t.Errorf("mail: %s", mail)
	}
	// The owner's own devices do not notice, wherever they are now.
	home.address = "203.0.113.1"
	for _, b := range []*browser{home, phone} {
		if status, body := b.login(u.Email, newPass); status != http.StatusOK {
			t.Errorf("a known device: %d %v", status, body)
		}
	}
	// Nor does anybody else.
	other := a.owner("ali@example.com")
	if status, _ := stranger.login(other.Email, newPass); status != http.StatusOK {
		t.Errorf("another account: %d", status)
	}
	// Having signed in to one account makes nobody known to another.
	forged := a.browser("203.0.113.9")
	forged.cookies[deviceCookie+u.ID] = stranger.cookies[deviceCookie+other.ID]
	if status, _ := forged.login(u.Email, newPass); status != http.StatusTooManyRequests {
		t.Errorf("with the cookie of another account: %d", status)
	}
	// The mail that replaces the password lets the owner in on a new device.
	status, body := stranger.do(http.MethodPost, "/auth/password/forgot", "", map[string]string{"email": u.Email})
	if status != http.StatusAccepted {
		t.Fatalf("forgot: %d", status)
	}
	code := resetCode.FindString(a.mail())
	if status, body = stranger.do(http.MethodPost, "/auth/password/reset", "", map[string]any{"id": body["id"], "code": code, "password": otherPass}); status != http.StatusOK {
		t.Fatalf("reset: %d %v", status, body)
	}
	if status, _ = stranger.login(u.Email, otherPass); status != http.StatusOK {
		t.Errorf("the device the mail let in: %d", status)
	}
}

func TestAnUnknownEmailIsRefusedLikeAnyOther(t *testing.T) {
	a := newPasswordAPI(t, true)
	for i := range triesPerDay {
		if status, _ := a.browser(fmt.Sprintf("198.51.100.%d", i+1)).login("nobody@example.com", "wrong"); status != http.StatusUnauthorized {
			t.Fatalf("try %d: %d", i, status)
		}
	}
	if status, body := a.browser("203.0.113.1").login("nobody@example.com", "wrong"); status != http.StatusTooManyRequests || body["code"] != "too_many_today" {
		t.Errorf("one more: %d %v", status, body)
	}
	a.noMail()
}

func TestAKnownDeviceIsLimitedToo(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	b := a.browser("192.0.2.1")
	b.login(u.Email, newPass)
	for i := range triesAtOnce {
		b.address = fmt.Sprintf("198.51.100.%d", i+1)
		if status, _ := b.login(u.Email, "wrong"); status != http.StatusUnauthorized {
			t.Fatalf("try %d: %d", i, status)
		}
	}
	if status, body := b.login(u.Email, newPass); status != http.StatusTooManyRequests || body["code"] != "too_many_tries" {
		t.Errorf("one more: %d %v", status, body)
	}
	if status, _ := a.browser("192.0.2.2").login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("another device: %d", status)
	}
	// Right ones cost the server a password hash as well.
	busy := a.browser("192.0.2.3")
	busy.login(u.Email, newPass)
	for i := range maxSignInsPerAddress {
		if status, _ := busy.login(u.Email, newPass); status != http.StatusOK {
			t.Fatalf("sign-in %d: %d", i, status)
		}
	}
	if status, _ := busy.login(u.Email, newPass); status != http.StatusTooManyRequests {
		t.Errorf("one more sign-in: %d", status)
	}
	if status, _ := a.browser("192.0.2.3").login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("another device at its address: %d", status)
	}
}

// Whoever has a session, or had one, can have any number of devices.
func TestManyKnownDevicesGuessingOnePassword(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, refresh := a.session(u.Email, newPass)
	devices := func(n int) (all []*browser) {
		for range n {
			b := a.browser("198.51.100.1")
			if status, _ := b.do(http.MethodPost, "/auth/refresh", "", map[string]string{"refresh_token": refresh}); status != http.StatusOK || len(b.cookies) != 1 {
				t.Fatalf("refresh: %d %v", status, b.cookies)
			}
			all = append(all, b)
		}
		return all
	}
	guess := func(all []*browser) (tries int) {
		for _, b := range all {
			for range triesAtOnce {
				if status, _ := b.login(u.Email, "wrong"); status == http.StatusUnauthorized {
					tries++
				}
			}
		}
		return tries
	}

	stolen := devices(30)
	home := a.browser("192.0.2.1")
	status, body := home.do(http.MethodPut, "/auth/password", access, map[string]string{"current": newPass, "password": otherPass})
	if status != http.StatusOK || len(home.cookies) != 1 {
		t.Fatalf("new password: %d %v", status, body)
	}
	a.mail() // about that
	// Those from before the new password count as one.
	if tries := guess(stolen); tries != triesAtOnce {
		t.Errorf("devices from before the new password: %d tries", tries)
	}
	a.noMail()

	refresh = body["refresh_token"].(string)
	if tries := guess(devices(30)); tries != knownPerDay-triesAtOnce {
		t.Errorf("devices of the account: %d tries", tries)
	}
	if mail := a.mail(); !strings.HasPrefix(mail, u.Email+"\n") || !strings.Contains(mail, "yanlış şifre") {
		t.Errorf("mail: %s", mail)
	}
	if status, body := a.browser("192.0.2.2").login(u.Email, otherPass); status != http.StatusOK {
		t.Errorf("a new device: %d %v", status, body)
	}
}

// Tickets and device tokens open nothing by themselves.
func TestOtherTokensAreNoSession(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	base := Claims{Kind: KindUser}
	base.Subject = u.ID
	for _, typ := range []string{TypeTicket, TypeDevice} {
		raw, err := a.m.sign(base, typ, time.Hour, time.Now())
		if err != nil {
			t.Fatal(err)
		}
		if me, again := a.alive(raw, raw); me || again {
			t.Errorf("%s: access %v, refresh %v", typ, me, again)
		}
		if typ != TypeTicket {
			if status, _ := a.browser("192.0.2.1").code(raw, "123456"); status != http.StatusGone {
				t.Errorf("%s as a ticket: %d", typ, status)
			}
		}
	}
	access, refresh := a.session(u.Email, newPass)
	for _, raw := range []string{access, refresh} {
		if status, _ := a.browser("192.0.2.1").code(raw, "123456"); status != http.StatusGone {
			t.Errorf("a session as a ticket: %d", status)
		}
	}
}

// turnOn gives an account a second step, and returns its secret and recovery
// codes.
func (a *passwordAPI) turnOn(token, password string) (secret string, recovery []string) {
	a.t.Helper()
	b := a.browser("192.0.2.200")
	status, body := b.do(http.MethodPost, "/auth/two-factor/setup", token, map[string]string{"password": password})
	secret, _ = body["secret"].(string)
	if status != http.StatusOK || !strings.HasPrefix(body["uri"].(string), "otpauth://totp/") {
		a.t.Fatalf("setup: %d %v", status, body)
	}
	if status, body = b.do(http.MethodPost, "/auth/two-factor/enable", token, map[string]string{"code": codeAt(secret, 0)}); status != http.StatusOK {
		a.t.Fatalf("enable: %d %v", status, body)
	}
	for _, c := range body["recovery_codes"].([]any) {
		recovery = append(recovery, c.(string))
	}
	return secret, recovery
}

// codeAt is the code of the step so far from now.
func codeAt(secret string, step int64) string {
	key, _ := base32Plain.DecodeString(secret)
	return totpCode(key, time.Now().Unix()/totpPeriod+step)
}

func TestTwoStepSignIn(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, refresh := a.session(u.Email, newPass)
	b := a.browser("192.0.2.1")

	// The panel somebody left open is not enough to turn it on.
	if status, body := b.do(http.MethodPost, "/auth/two-factor/setup", access, map[string]string{"password": "wrong"}); status != http.StatusForbidden || body["code"] != "wrong_password" {
		t.Errorf("setup with a wrong password: %d %v", status, body)
	}
	if status, body := b.do(http.MethodPost, "/auth/two-factor/enable", access, map[string]string{"code": "123456"}); status != http.StatusGone || body["code"] != "setup_expired" {
		t.Errorf("enable before setup: %d %v", status, body)
	}
	// Showing the QR code changes nothing yet: whoever gives up is not locked out.
	b.do(http.MethodPost, "/auth/two-factor/setup", access, map[string]string{"password": newPass})
	if status, body := b.do(http.MethodPost, "/auth/two-factor/enable", access, map[string]string{"code": "12"}); status != http.StatusBadRequest || body["code"] != "bad_code" {
		t.Errorf("enable with a wrong code: %d %v", status, body)
	}
	if status, _ := b.login(u.Email, newPass); status != http.StatusOK {
		t.Fatalf("sign in after an unfinished setup: %d", status)
	}

	secret, recovery := a.turnOn(access, newPass)
	if mail := a.mail(); !strings.Contains(mail, "iki adımlı giriş açıldı") {
		t.Errorf("mail: %s", mail)
	}
	if me, again := a.alive(access, refresh); !me || !again {
		t.Error("turning it on ended the session")
	}
	if status, body := b.do(http.MethodPost, "/auth/two-factor/setup", access, map[string]string{"password": newPass}); status != http.StatusConflict || body["code"] != "already_on" {
		t.Errorf("setup again: %d %v", status, body)
	}

	// The password alone gets a ticket and nothing else, also on a known device.
	status, body := b.login(u.Email, newPass)
	if status != http.StatusAccepted || body["two_factor"] != true || body["access_token"] != nil || body["user"] != nil {
		t.Fatalf("password: %d %v", status, body)
	}
	ticket := body["ticket"]
	if status, body := b.code(ticket, "000"); status != http.StatusBadRequest || body["code"] != "bad_code" {
		t.Errorf("wrong code: %d %v", status, body)
	}
	if status, _ := b.code(ticket, codeAt(secret, 0)); status != http.StatusBadRequest {
		t.Errorf("the code that turned it on, again: %d", status)
	}
	next := codeAt(secret, 1)
	if status, body := b.code(ticket, next[:3]+" "+next[3:]); status != http.StatusOK || body["access_token"] == "" {
		t.Fatalf("code: %d %v", status, body)
	}
	if status, _ := b.code(ticket, next); status != http.StatusBadRequest {
		t.Errorf("a code twice: %d", status)
	}
	if status, _ := b.code(ticket, recovery[0]); status != http.StatusOK {
		t.Errorf("recovery code: %d", status)
	}
	if status, _ := b.code(ticket, recovery[0]); status != http.StatusBadRequest {
		t.Errorf("recovery code twice: %d", status)
	}
	if _, body := b.do(http.MethodGet, "/auth/two-factor", access, nil); body["enabled"] != true || body["recovery_left"] != float64(recoveryCodes-1) {
		t.Errorf("state: %v", body)
	}

	// New recovery codes replace the old ones.
	status, body = b.do(http.MethodPost, "/auth/two-factor/recovery", access, map[string]string{"password": newPass, "code": recovery[1]})
	if status != http.StatusOK || len(body["recovery_codes"].([]any)) != recoveryCodes {
		t.Fatalf("new recovery codes: %d %v", status, body)
	}
	fresh := body["recovery_codes"].([]any)[0].(string)
	if status, _ := b.code(ticket, recovery[2]); status != http.StatusBadRequest {
		t.Errorf("an old recovery code: %d", status)
	}

	// Off takes both, and the password alone signs in again.
	for _, wrong := range []map[string]string{{"password": "wrong", "code": fresh}, {"password": newPass, "code": "123"}, {"password": newPass}} {
		if status, _ := b.do(http.MethodPost, "/auth/two-factor/disable", access, wrong); status == http.StatusOK {
			t.Fatalf("turned off with %v", wrong)
		}
	}
	if status, body := b.do(http.MethodPost, "/auth/two-factor/disable", access, map[string]string{"password": newPass, "code": fresh}); status != http.StatusOK {
		t.Fatalf("disable: %d %v", status, body)
	}
	if mail := a.mail(); !strings.Contains(mail, "iki adımlı giriş kapandı") {
		t.Errorf("mail: %s", mail)
	}
	if status, _ := b.login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("sign in afterwards: %d", status)
	}
}

func TestSecondStepIsKept(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, _ := a.session(u.Email, newPass)
	secret, recovery := a.turnOn(access, newPass)
	_, admin, _ := a.login("admin@test.local", adminPass)
	a.turnOn(admin, adminPass) // an account from the server's settings can too
	if raw := a.settings.values[twoFactorKey]; strings.Contains(raw, recovery[0]) || strings.Contains(a.settings.values[accountsKey], secret) {
		t.Error("a recovery code is saved, or an older server would find the secret among the accounts")
	}

	load := func(email string) (*UserStore, *User) {
		t.Helper()
		s, err := NewUserStore(nil, email, adminPass, zap.NewNop().Sugar())
		if err != nil {
			t.Fatal(err)
		}
		if _, err := s.Load(a.settings, zap.NewNop().Sugar()); err != nil {
			t.Fatal(err)
		}
		has, _ := s.Get(u.ID)
		return s, has
	}
	s, has := load("admin@test.local")
	if boss, _ := s.byAddress("admin@test.local"); !has.TwoFactor || !boss.TwoFactor {
		t.Fatalf("after a restart: %v %v", has.TwoFactor, boss.TwoFactor)
	}
	if ok, _ := s.useCode(u.ID, codeAt(secret, 0)); ok {
		t.Error("a code from before the restart works again")
	}

	// While the server names another admin, the second step of the first waits.
	s, _ = load("another@test.local")
	if ok, err := s.useCode(u.ID, recovery[0]); !ok || err != nil {
		t.Fatal(ok, err)
	}
	s, _ = load("admin@test.local")
	if boss, _ := s.byAddress("admin@test.local"); !boss.TwoFactor {
		t.Error("the admin's second step is lost")
	}

	// A deleted account takes its own along.
	if err := s.Remove(u.ID); err != nil {
		t.Fatal(err)
	}
	if strings.Contains(a.settings.values[twoFactorKey], u.ID) {
		t.Error("the secret of a deleted account is kept")
	}

	// Nobody is let in with a password alone because the row cannot be read.
	a.settings.values[twoFactorKey] = "{"
	broken, _ := NewUserStore(nil, "admin@test.local", adminPass, zap.NewNop().Sugar())
	if _, err := broken.Load(a.settings, zap.NewNop().Sugar()); err == nil || !strings.Contains(err.Error(), twoFactorKey) {
		t.Errorf("an unreadable row: %v", err)
	}
}

func TestAMailIsNoSecondStep(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, _ := a.session(u.Email, newPass)
	_, recovery := a.turnOn(access, newPass)
	a.mail()

	b := a.browser("192.0.2.1")
	_, ticket := b.login(u.Email, newPass)
	_, body := b.do(http.MethodPost, "/auth/password/forgot", "", map[string]string{"email": u.Email})
	code := resetCode.FindString(a.mail())
	status, body := b.do(http.MethodPost, "/auth/password/reset", "", map[string]any{"id": body["id"], "code": code, "password": otherPass})
	if status != http.StatusAccepted || body["access_token"] != nil {
		t.Fatalf("reset: %d %v", status, body)
	}
	if status, _ := b.code(ticket["ticket"], recovery[0]); status != http.StatusGone {
		t.Errorf("a ticket from the old password: %d", status)
	}
	if status, _ := b.code(body["ticket"], recovery[0]); status != http.StatusOK {
		t.Errorf("the code after the mail: %d", status)
	}
}

func TestCodesCannotBeGuessed(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, _ := a.session(u.Email, newPass)
	_, recovery := a.turnOn(access, newPass)
	a.mail()
	b := a.browser("192.0.2.1")
	_, body := b.login(u.Email, newPass)
	for i := range codesPerDay {
		b.address = fmt.Sprintf("198.51.100.%d", i+1)
		if status, _ := b.code(body["ticket"], "123"); status != http.StatusBadRequest {
			t.Fatalf("try %d: %d", i, status)
		}
	}
	if status, body := b.code(body["ticket"], recovery[0]); status != http.StatusTooManyRequests || body["code"] != "too_many_codes" {
		t.Errorf("one more: %d %v", status, body)
	}
	if mail := a.mail(); !strings.Contains(mail, "başkası biliyor") {
		t.Errorf("mail: %s", mail)
	}
	// The owner, who is signed in, shuts them out with a new password.
	status, tokens := b.do(http.MethodPut, "/auth/password", access, map[string]string{"current": newPass, "password": otherPass})
	if status != http.StatusOK || tokens["access_token"] == nil {
		t.Fatalf("new password: %d %v", status, tokens)
	}
	if _, body = b.login(u.Email, otherPass); body["ticket"] == nil {
		t.Fatalf("%v", body)
	}
	if status, _ := b.code(body["ticket"], recovery[0]); status != http.StatusOK {
		t.Errorf("after the new password: %d", status)
	}
	// But not again and again.
	password, wrong := otherPass, codesPerDay
	for i := range 5 {
		_, body = b.login(u.Email, password)
		for range codesPerDay {
			if status, _ = b.code(body["ticket"], "123"); status == http.StatusBadRequest {
				wrong++
			}
		}
		current := password
		password = fmt.Sprintf("yet-another-password-%d", i)
		if status, tokens = b.do(http.MethodPut, "/auth/password", tokens["access_token"].(string), map[string]string{"current": current, "password": password}); status != http.StatusOK {
			t.Fatalf("password %d: %d %v", i, status, tokens)
		}
	}
	if wrong != codesInAll {
		t.Errorf("%d wrong codes were taken in a day", wrong)
	}
}

func TestAnAdminTurnsTheSecondStepOff(t *testing.T) {
	a := newPasswordAPI(t, true)
	_, admin, _ := a.login("admin@test.local", adminPass)
	u, other := a.owner("ayse@example.com"), a.owner("ali@example.com")
	access, _ := a.session(u.Email, newPass)
	member, _ := a.session(other.Email, newPass)
	path := "/auth/users/" + u.ID + "/two-factor"
	if status, body := a.call(http.MethodDelete, path, admin, ""); status != http.StatusConflict || body["code"] != "not_on" {
		t.Errorf("nothing to turn off: %d %v", status, body)
	}
	a.turnOn(access, newPass)
	for name, token := range map[string]string{"nobody": "", "another account": member, "the account itself": access} {
		if status, _ := a.call(http.MethodDelete, path, token, ""); status == http.StatusOK {
			t.Errorf("%s turned it off", name)
		}
	}
	if status, body := a.call(http.MethodDelete, path, admin, ""); status != http.StatusOK || body["user"].(map[string]any)["two_factor"] != false {
		t.Errorf("admin: %d %v", status, body)
	}
	if status, _, _ := a.login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("sign in afterwards: %d", status)
	}
	// Their own takes a code, and a built-in one the server's console.
	a.turnOn(admin, adminPass)
	boss, _ := a.users.byAddress("admin@test.local")
	if status, _ := a.call(http.MethodDelete, "/auth/users/"+boss.ID+"/two-factor", admin, ""); status != http.StatusConflict {
		t.Errorf("a built-in account: %d", status)
	}
	if _, err := a.users.TurnTwoFactorOff(" Admin@test.local"); err != nil {
		t.Error(err)
	}
}

func TestSecondStepThatCannotBeSaved(t *testing.T) {
	a := newPasswordAPI(t, true)
	u := a.owner("ayse@example.com")
	access, _ := a.session(u.Email, newPass)
	b := a.browser("192.0.2.1")
	_, body := b.do(http.MethodPost, "/auth/two-factor/setup", access, map[string]string{"password": newPass})
	secret := body["secret"].(string)
	a.settings.fail = true
	if status, body := b.do(http.MethodPost, "/auth/two-factor/enable", access, map[string]string{"code": codeAt(secret, 0)}); status != http.StatusInternalServerError || body["code"] != "storage" {
		t.Errorf("enable: %d %v", status, body)
	}
	if status, _ := b.login(u.Email, newPass); status != http.StatusOK {
		t.Errorf("it is on although it was not saved: %d", status)
	}
	a.settings.fail = false
	if status, _ := b.do(http.MethodPost, "/auth/two-factor/enable", access, map[string]string{"code": codeAt(secret, 0)}); status != http.StatusOK {
		t.Errorf("enable again: %d", status)
	}
	// A full disk locks nobody out.
	a.settings.fail = true
	_, body = b.login(u.Email, newPass)
	if status, _ := b.code(body["ticket"], codeAt(secret, 1)); status != http.StatusOK {
		t.Errorf("sign in while nothing can be saved: %d", status)
	}
}

func TestSecondStepNeedsStorage(t *testing.T) {
	a := newAccountsAPI(t, nil)
	_, admin, _ := a.login("admin@test.local", adminPass)
	if status, body := a.call(http.MethodGet, "/auth/two-factor", admin, ""); status != http.StatusOK || body["available"] != false {
		t.Errorf("state: %d %v", status, body)
	}
	if status, body := a.call(http.MethodPost, "/auth/two-factor/setup", admin, `{"password":"`+adminPass+`"}`); status != http.StatusConflict || body["code"] != "storage_required" {
		t.Errorf("setup: %d %v", status, body)
	}
}
