package auth

// A new password for an account: by its owner, who knows the old one, or with a
// code sent to its email by who has forgotten it. Both end every session the
// account has.

import (
	"context"
	"errors"
	"net/http"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
	"golang.org/x/crypto/bcrypt"

	"uzek.local/control-plane/internal/limit"
)

const (
	// Requests for a code in an hour.
	resetsPerEmail   = 3
	resetsPerAddress = 10
	resetsInAll      = 100

	// mailTimeout bounds the mails nobody waits for.
	mailTimeout = time.Minute
)

// setPassword gives a panel-added account a new password. verified: its email
// has just been shown to be the owner's.
func (s *UserStore) setPassword(id, password string, verified bool) (*User, error) {
	if !goodPassword(password) {
		return nil, ErrBadPassword
	}
	hash, err := HashPassword(password) // slow on purpose: outside the lock
	if err != nil {
		return nil, err
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	before, ok := s.byID[id]
	switch {
	case !ok:
		return nil, ErrNotFound
	case before.Builtin:
		return nil, ErrBuiltin
	case s.settings == nil:
		return nil, ErrNoStorage
	}
	changed := *before
	changed.passwordHash = []byte(hash)
	changed.passwordVersion++
	changed.Unverified = before.Unverified && !verified
	s.add(&changed)
	if err := s.save(); err != nil {
		s.add(before)
		return nil, err
	}
	return &changed, nil
}

func (s *UserStore) byAddress(email string) (*User, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	u, ok := s.byEmail[normalizeEmail(email)]
	return u, ok
}

func resetMail(u *User, code string) (subject, text string) {
	note := ""
	if u.addedByOthers() {
		note = "\n\nBu hesabı size " + u.CreatedBy + " açtı; hesabı ve bilgisayarlarını onun firması yönetir. Onu tanımıyorsanız kodu girmeyin."
	}
	return "Uzak Ekran şifre kodunuz: " + code,
		"Merhaba,\n\nUzak Ekran hesabınıza yeni şifre vermek için bu kodu girin:\n\n    " + code +
			"\n\nKod " + codeMinutes + " dakika geçerlidir. Bunu isteyen siz değilseniz bu iletiyi silin, kodu da kimseye vermeyin; şifreniz değişmedi." + note + signature
}

func builtinMail() (subject, text string) {
	return "Uzak Ekran şifreniz panelden değişmez",
		"Uzak Ekran hesabınız için yeni şifre istendi. Bu hesap sunucunun ayar dosyasında tanımlı; şifresi yalnız orada değiştirilir.\n\nBunu isteyen siz değilseniz bir şey yapmanız gerekmez." + signature
}

func changedMail() (subject, text string) {
	return "Uzak Ekran şifreniz değişti",
		"Merhaba,\n\nUzak Ekran hesabınızın şifresi az önce değişti ve açık oturumlar kapatıldı.\n\nBunu siz yapmadıysanız panelin giriş ekranında \"Şifremi unuttum\"u seçip hemen yeni şifre verin." + signature
}

// PasswordOptions configure RegisterPasswordRoutes.
type PasswordOptions struct {
	// Mail sends the codes. Nil: a forgotten password cannot be replaced.
	Mail func(ctx context.Context, to, subject, text string) error
	// Changed is called after an account's password changed: its tokens are not
	// valid any more, and what it has open has to be closed.
	Changed func(user string)
	Log     *zap.SugaredLogger
}

// RegisterPasswordRoutes mounts:
//
//	POST /auth/password/forgot  {email}               anybody
//	POST /auth/password/reset   {id, code, password}  anybody
//	PUT  /auth/password         {current, password}   who is signed in
//
// The first answers the same {id} for every email. The others answer like a
// sign-in.
func RegisterPasswordRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, o PasswordOptions) {
	codes := newWaiting()
	perEmail := limit.New(resetsPerEmail, time.Hour)
	perAddress := limit.New(resetsPerAddress, time.Hour)
	inAll := limit.New(resetsInAll, time.Hour)
	wrong := limit.New(5, 15*time.Minute)

	fail := func(c *gin.Context, err error) {
		switch {
		case errors.Is(err, ErrBadPassword):
			c.JSON(http.StatusBadRequest, gin.H{"error": err.Error(), "code": "bad_password"})
		case errors.Is(err, ErrBuiltin):
			c.JSON(http.StatusConflict, gin.H{"error": "the password of this account is set on the server", "code": "builtin_account"})
		case errors.Is(err, ErrNoStorage):
			c.JSON(http.StatusConflict, gin.H{"error": err.Error(), "code": "storage_required"})
		case errors.Is(err, ErrNotFound):
			c.JSON(http.StatusGone, gin.H{"error": "the code is no longer valid", "code": "code_expired"})
		case errors.Is(err, ErrTooMany):
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many requests, try again later", "code": "too_many_resets"})
		default:
			o.Log.Errorw("Password change failed", "error", err)
			c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
		}
	}

	// send mails without letting anybody wait: how long it takes, or that it
	// failed, would tell a stranger that the email has an account.
	send := func(to, subject, text string) {
		if o.Mail == nil {
			return
		}
		go func() {
			ctx, cancel := context.WithTimeout(context.Background(), mailTimeout)
			defer cancel()
			if err := o.Mail(ctx, to, subject, text); err != nil {
				o.Log.Errorw("Could not send a mail about a password", "error", err)
			}
		}()
	}

	// replace sets the password and signs in with it.
	replace := func(c *gin.Context, id, password string, verified bool) {
		u, err := users.setPassword(id, password, verified)
		if err != nil {
			fail(c, err)
			return
		}
		if o.Changed != nil {
			o.Changed(u.ID)
		}
		o.Log.Infow("Password changed", "account", u.ID, "by mail", verified, "ip", c.ClientIP())
		subject, text := changedMail()
		send(u.Email, subject, text)
		pair, err := m.GenerateUserToken(u)
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}
		c.JSON(http.StatusOK, tokenResponse(pair, u))
	}

	g.POST("/auth/password/forgot", func(c *gin.Context) {
		if o.Mail == nil || !users.CanStore() {
			c.JSON(http.StatusForbidden, gin.H{"error": "this server sends no mail", "code": "reset_closed"})
			return
		}
		var req struct {
			Email string `json:"email"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "email is required", "code": "bad_request"})
			return
		}
		email, address := normalizeEmail(req.Email), limit.Address(c.ClientIP())
		if !goodEmail(email) {
			c.JSON(http.StatusBadRequest, gin.H{"error": ErrInvalidEmail.Error(), "code": "invalid_email"})
			return
		}
		if perAddress.Blocked(address) || inAll.Blocked("") || perEmail.Blocked(email) {
			o.Log.Warnw("Too many requests for a new password", "ip", address)
			fail(c, ErrTooMany)
			return
		}
		perAddress.Add(address)
		inAll.Add("")
		perEmail.Add(email)

		code, err := newCode()
		if err != nil {
			fail(c, err)
			return
		}
		p := &pending{code: code}
		u, known := users.byAddress(email)
		if known && !u.Builtin {
			p.user = u
		}
		id, err := codes.keep(p)
		if err != nil {
			fail(c, err)
			return
		}
		if known {
			subject, text := builtinMail()
			if p.user != nil {
				subject, text = resetMail(u, code)
			}
			send(u.Email, subject, text)
		}
		c.JSON(http.StatusAccepted, gin.H{"id": id, "expires_in": int(codeTTL.Seconds())})
	})

	g.POST("/auth/password/reset", func(c *gin.Context) {
		var req struct {
			ID       string `json:"id" binding:"required"`
			Code     string `json:"code" binding:"required"`
			Password string `json:"password"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "id, code and password are required", "code": "bad_request"})
			return
		}
		if !goodPassword(req.Password) {
			fail(c, ErrBadPassword) // before the code is used up
			return
		}
		p, known := codes.take(req.ID, strings.Join(strings.Fields(req.Code), ""))
		switch {
		case !known:
			fail(c, ErrNotFound)
		case p == nil:
			c.JSON(http.StatusBadRequest, gin.H{"error": "wrong code", "code": "bad_code"})
		default:
			replace(c, p.user.ID, req.Password, true)
		}
	})

	g.PUT("/auth/password", m.GinMiddleware(), RequireKind(KindUser, KindMeeting), func(c *gin.Context) {
		var req struct {
			Current  string `json:"current"`
			Password string `json:"password"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "current and password are required", "code": "bad_request"})
			return
		}
		u, ok := users.Get(c.GetString(CtxUserID))
		switch {
		case !ok:
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
			return
		case u.Builtin:
			fail(c, ErrBuiltin)
			return
		case !goodPassword(req.Password):
			fail(c, ErrBadPassword)
			return
		case wrong.Blocked(u.ID):
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many failed attempts, try again later", "code": "too_many_tries"})
			return
		}
		if bcrypt.CompareHashAndPassword(u.passwordHash, []byte(req.Current)) != nil {
			wrong.Add(u.ID)
			c.JSON(http.StatusForbidden, gin.H{"error": "the current password is wrong", "code": "wrong_password"})
			return
		}
		wrong.Reset(u.ID)
		replace(c, u.ID, req.Password, false)
	})
}
