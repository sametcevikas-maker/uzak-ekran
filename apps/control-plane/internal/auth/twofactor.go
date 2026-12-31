package auth

// Two-step sign-in (ADR-022): besides the password an account asks for the code
// of an authenticator app, or for one of the recovery codes that were shown once
// when it was turned on.

import (
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"slices"
	"sync"
	"time"

	"github.com/gin-gonic/gin"
)

// twoFactorKey is the settings row that says which accounts have a second step.
// Not in the rows of the accounts: built-in ones have none, and a control plane
// from before this feature drops from those rows what it does not know.
const twoFactorKey = "two_factor"

const (
	// setupTime is how long somebody has to scan the QR code and type the first
	// code.
	setupTime = 15 * time.Minute
	maxSetups = 1000
)

var (
	// ErrTwoFactorUnreadable: nobody can say who has a second step. The server
	// must not go on as if nobody had.
	ErrTwoFactorUnreadable = errors.New("the saved two-step sign-ins cannot be read (settings row " + twoFactorKey + ")")

	errAlreadyOn    = errors.New("two-step sign-in is already on")
	errNotOn        = errors.New("two-step sign-in is off")
	errSetupExpired = errors.New("start again: the QR code is no longer valid")
	errBadCode      = errors.New("wrong code")
)

// twoFactor is the second step of an account. Like the account it is replaced
// when it changes, never written to.
type twoFactor struct {
	Secret string    `json:"secret"` // base32
	Since  time.Time `json:"since"`
	// Step is the time step of the last code that was used: each works once.
	Step int64 `json:"step,omitempty"`
	// Recovery holds the SHA-256 of the recovery codes that are left.
	Recovery []string `json:"recovery,omitempty"`
}

// use returns what is left of t after code, nil when it is not a code of t.
func (t *twoFactor) use(code string, now time.Time) *twoFactor {
	left := *t
	code = cleanCode(code)
	if len(code) == recoveryLength {
		i := slices.Index(t.Recovery, recoveryHash(code))
		if i < 0 {
			return nil
		}
		left.Recovery = slices.Delete(slices.Clone(t.Recovery), i, i+1)
		return &left
	}
	step, ok := totpStep(t.Secret, code, t.Step, now)
	if !ok {
		return nil
	}
	left.Step = step
	return &left
}

func (u *User) withTwoFactor(t *twoFactor) *User {
	changed := *u
	changed.second, changed.TwoFactor = t, t != nil
	return &changed
}

// loadTwoFactor reads who has a second step; the caller holds s.mu. Those whose
// account is not there (yet) wait in s.secondOf.
func (s *UserStore) loadTwoFactor(settings SettingsStore) error {
	raw, found, err := settings.GetSetting(twoFactorKey)
	if err != nil {
		return fmt.Errorf("%w: %w", ErrTwoFactorUnreadable, err)
	}
	if !found {
		return nil
	}
	s.secondOf = nil
	if err := json.Unmarshal([]byte(raw), &s.secondOf); err != nil {
		return fmt.Errorf("%w: %w", ErrTwoFactorUnreadable, err)
	}
	for _, u := range s.byID {
		s.addSaved(u)
	}
	return nil
}

// addSaved adds an account with the second step it had.
func (s *UserStore) addSaved(u *User) {
	if t, ok := s.secondOf[u.ID]; ok {
		u = u.withTwoFactor(&t)
		delete(s.secondOf, u.ID)
	}
	s.add(u)
}

// twoFactorRow is the settings row; the caller holds s.mu.
func (s *UserStore) twoFactorRow() (string, error) {
	row := maps.Clone(s.secondOf)
	if row == nil {
		row = map[string]twoFactor{}
	}
	for _, u := range s.byID {
		if u.second != nil {
			row[u.ID] = *u.second
		}
	}
	raw, err := json.Marshal(row)
	return string(raw), err
}

// changeTwoFactor replaces the second step of an account with what change makes
// of it.
func (s *UserStore) changeTwoFactor(id string, change func(*twoFactor) (*twoFactor, error)) (*User, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	before, ok := s.byID[id]
	switch {
	case !ok:
		return nil, ErrNotFound
	case s.settings == nil:
		return nil, ErrNoStorage
	}
	t, err := change(before.second)
	if err != nil {
		return nil, err
	}
	after := before.withTwoFactor(t)
	s.add(after)
	if err := s.save(); err != nil {
		s.add(before)
		return nil, err
	}
	return after, nil
}

// TurnTwoFactorOff lets an account in with its password alone.
func (s *UserStore) TurnTwoFactorOff(email string) (*User, error) {
	u, ok := s.byAddress(email)
	if !ok {
		return nil, ErrNotFound
	}
	return s.turnOff(u.ID)
}

func (s *UserStore) turnOff(id string) (*User, error) {
	return s.changeTwoFactor(id, func(t *twoFactor) (*twoFactor, error) {
		if t == nil {
			return nil, errNotOn
		}
		return nil, nil
	})
}

// useCode takes a code of an account's second step. Each works once; saveErr
// says that a restart would forget that this one was used.
func (s *UserStore) useCode(id, code string) (ok bool, saveErr error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	u, ok := s.byID[id]
	if !ok || u.second == nil {
		return false, nil
	}
	left := u.second.use(code, time.Now())
	if left == nil {
		return false, nil
	}
	s.add(u.withTwoFactor(left))
	if s.settings == nil {
		return true, ErrNoStorage
	}
	return true, s.save()
}

func twoFactorMail(on bool) (subject, text string) {
	if on {
		return "Uzak Ekran'da iki adımlı giriş açıldı",
			"Merhaba,\n\nUzak Ekran hesabınıza artık şifrenizle birlikte telefonunuzdaki uygulamanın koduyla giriliyor.\n\nBunu siz yapmadıysanız hesabınızı yöneten kişiye hemen haber verin." + signature
	}
	return "Uzak Ekran'da iki adımlı giriş kapandı",
		"Merhaba,\n\nUzak Ekran hesabınıza artık yalnız şifreyle giriliyor.\n\nBunu siz ya da hesabınızı yöneten kişi yapmadıysa şifrenizi hemen değiştirin ve iki adımlı girişi yeniden açın." + signature
}

// setups are the second steps being turned on: the secret was shown, and the
// first code is awaited.
type setups struct {
	mu   sync.Mutex
	byID map[string]setup
}

type setup struct {
	secret  string
	expires time.Time
}

func (s *setups) start(user, secret string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	now := time.Now()
	maps.DeleteFunc(s.byID, func(_ string, w setup) bool { return now.After(w.expires) })
	if _, again := s.byID[user]; !again && len(s.byID) >= maxSetups {
		return ErrTooMany
	}
	s.byID[user] = setup{secret: secret, expires: now.Add(setupTime)}
	return nil
}

func (s *setups) secret(user string) (string, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	w, ok := s.byID[user]
	return w.secret, ok && time.Now().Before(w.expires)
}

func (s *setups) done(user string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	delete(s.byID, user)
}

// twoFactorRoutes mounts, for who is signed in:
//
//	GET  /auth/two-factor                            {available, enabled, since, recovery_left}
//	POST /auth/two-factor/setup     {password}       {secret, uri}
//	POST /auth/two-factor/enable    {code}           {recovery_codes}
//	POST /auth/two-factor/recovery  {password, code} {recovery_codes}
//	POST /auth/two-factor/disable   {password, code}
//
// The password is asked for again so that a panel somebody left open is not
// enough to lock them out, or to take the second step away.
func (s *signIns) twoFactorRoutes(g *gin.RouterGroup) {
	r := g.Group("/auth/two-factor", s.m.GinMiddleware(), RequireKind(KindUser, KindMeeting))
	waiting := &setups{byID: map[string]setup{}}

	fail := func(c *gin.Context, err error) {
		for _, known := range []struct {
			err    error
			status int
			code   string
		}{
			{errBadCode, http.StatusBadRequest, "bad_code"},
			{errAlreadyOn, http.StatusConflict, "already_on"},
			{errNotOn, http.StatusConflict, "not_on"},
			{errSetupExpired, http.StatusGone, "setup_expired"},
			{ErrNoStorage, http.StatusConflict, "storage_required"},
			{ErrTooMany, http.StatusServiceUnavailable, "too_many"},
			{ErrNotFound, http.StatusUnauthorized, "account_not_found"},
		} {
			if errors.Is(err, known.err) {
				c.JSON(known.status, gin.H{"error": known.err.Error(), "code": known.code})
				return
			}
		}
		s.log.Errorw("Two-step sign-in not changed", "error", err)
		c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
	}

	// caller reads a request of the signed-in account.
	caller := func(c *gin.Context, req any) (*User, bool) {
		if req != nil {
			if err := c.ShouldBindJSON(req); err != nil {
				c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
				return nil, false
			}
		}
		u, ok := s.users.Get(c.GetString(CtxUserID))
		if !ok {
			fail(c, ErrNotFound)
		}
		return u, ok
	}

	// proven is caller for what needs the password and a code.
	proven := func(c *gin.Context) (*User, bool) {
		var req struct {
			Password string `json:"password"`
			Code     string `json:"code"`
		}
		u, ok := caller(c, &req)
		if !ok || !s.users.checkOwnPassword(c, u, req.Password) {
			return nil, false
		}
		if u.second == nil {
			fail(c, errNotOn)
			return nil, false
		}
		return u, s.checkCode(c, u, req.Code)
	}

	changed := func(c *gin.Context, u *User) {
		s.log.Infow("Two-step sign-in changed", "account", u.ID, "on", u.TwoFactor, "by", c.GetString(CtxUserID))
		s.twoFactorChanged(u)
	}

	r.GET("", func(c *gin.Context) {
		u, ok := caller(c, nil)
		if !ok {
			return
		}
		out := gin.H{"available": s.users.CanStore(), "enabled": u.TwoFactor}
		if u.second != nil {
			out["since"], out["recovery_left"] = u.second.Since, len(u.second.Recovery)
		}
		c.JSON(http.StatusOK, out)
	})

	r.POST("/setup", func(c *gin.Context) {
		var req struct {
			Password string `json:"password"`
		}
		u, ok := caller(c, &req)
		if !ok {
			return
		}
		if !s.users.CanStore() {
			fail(c, ErrNoStorage)
			return
		}
		if u.second != nil {
			fail(c, errAlreadyOn)
			return
		}
		if !s.users.checkOwnPassword(c, u, req.Password) {
			return
		}
		secret, err := newSecret()
		if err == nil {
			err = waiting.start(u.ID, secret)
		}
		if err != nil {
			fail(c, err)
			return
		}
		c.JSON(http.StatusOK, gin.H{"secret": secret, "uri": totpURI(u.Email, secret)})
	})

	r.POST("/enable", func(c *gin.Context) {
		var req struct {
			Code string `json:"code"`
		}
		u, ok := caller(c, &req)
		if !ok {
			return
		}
		secret, ok := waiting.secret(u.ID)
		if !ok {
			fail(c, errSetupExpired)
			return
		}
		// Whoever types the code was shown the secret: guessing gains nothing.
		first := (&twoFactor{Secret: secret, Since: time.Now().UTC()}).use(req.Code, time.Now())
		if first == nil {
			fail(c, errBadCode)
			return
		}
		codes, hashes, err := newRecoveryCodes()
		if err != nil {
			fail(c, err)
			return
		}
		first.Recovery = hashes
		u, err = s.users.changeTwoFactor(u.ID, func(t *twoFactor) (*twoFactor, error) {
			if t != nil {
				return nil, errAlreadyOn
			}
			return first, nil
		})
		if err != nil {
			fail(c, err)
			return
		}
		waiting.done(u.ID)
		changed(c, u)
		c.JSON(http.StatusOK, gin.H{"recovery_codes": codes})
	})

	r.POST("/recovery", func(c *gin.Context) {
		u, ok := proven(c)
		if !ok {
			return
		}
		codes, hashes, err := newRecoveryCodes()
		if err == nil {
			_, err = s.users.changeTwoFactor(u.ID, func(t *twoFactor) (*twoFactor, error) {
				if t == nil {
					return nil, errNotOn
				}
				again := *t
				again.Recovery = hashes
				return &again, nil
			})
		}
		if err != nil {
			fail(c, err)
			return
		}
		s.log.Infow("New recovery codes", "account", u.ID)
		c.JSON(http.StatusOK, gin.H{"recovery_codes": codes})
	})

	r.POST("/disable", func(c *gin.Context) {
		u, ok := proven(c)
		if !ok {
			return
		}
		u, err := s.users.turnOff(u.ID)
		if err != nil {
			fail(c, err)
			return
		}
		changed(c, u)
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})
}
