package auth

// Signing in: with a password and, for accounts that have one, a second step
// (twofactor.go). ADR-022 says how often either may be tried.

import (
	"errors"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/limit"
)

const (
	maxEmail             = 254 // RFC 5321
	maxSignInsPerAddress = 60  // in 15 minutes; an office shares one address, a known device has its own

	// triesAtOnce bounds the wrong passwords one visitor types for an email in
	// 15 minutes.
	triesAtOnce = 5
	// triesPerDay bounds the wrong passwords for an email in a day from all the
	// devices together that never signed in to it, wherever they are. A device
	// that did has as many of its own, so that strangers cannot lock anybody out.
	triesPerDay = 20
	// knownPerDay bounds those of an account's known devices together: one that
	// signed in can make itself any number of devices.
	knownPerDay = 60
	// codesPerDay bounds the wrong codes of an account in a day, whatever device
	// they come from: only who has the password gets to try one, and a new
	// password starts the count anew. Three codes of a million fit at a time.
	codesPerDay = 20
	// codesInAll bounds them whatever the password: who reads the owner's mail
	// can replace it again and again.
	codesInAll = 60

	// ticketTime is how long somebody has to type the code after the password.
	ticketTime = 10 * time.Minute

	// deviceTime is how long a device that signed in is known. Browsers keep no
	// cookie for more than 400 days.
	deviceTime = 365 * 24 * time.Hour
	// deviceCookie goes before the account's ID in the cookie's name.
	deviceCookie = "uzek_device_"
	// earlierDevices is the one device that all are which last signed in with an
	// earlier password: the owner's, but maybe also those of who made them change it.
	earlierDevices = "earlier|"
)

// SignInOptions configure RegisterUserRoutes.
type SignInOptions struct {
	// Mail tells people that somebody is guessing their password, and that
	// two-step sign-in was turned on or off.
	Mail Mail
	Log  *zap.SugaredLogger
	// Companies lets those who signed up delete their own account (leave.go).
	// Nil: nobody can.
	Companies *companies.Store
	// Removed is called with an account that deleted itself, to close what it had
	// open and delete what goes with it.
	Removed func(*User)
	// Computers counts a company's computers. Nil: they are not told.
	Computers func(company string) int
}

type signIns struct {
	m     *Manager
	users *UserStore
	mail  Mail
	log   *zap.SugaredLogger

	companies *companies.Store
	removed   func(*User)
	computers func(company string) int

	perAddress, atOnce, perDay, known, codes, allCodes *limit.Limiter
	// told keeps the mails about guessing to one a day.
	told *limit.Limiter
}

// device returns what names the device of a request, if it signed in to the
// account before, and whether it needs no new cookie yet.
func (m *Manager) device(c *gin.Context, u *User) (id string, fresh bool) {
	raw, err := c.Cookie(deviceCookie + u.ID)
	if err != nil {
		return "", false
	}
	claims, err := m.parse(raw)
	if err != nil || claims.Type != TypeDevice || claims.Subject != u.ID {
		return "", false
	}
	if claims.Password != u.passwordVersion {
		return earlierDevices + u.ID, false
	}
	return claims.ID, time.Until(claims.ExpiresAt.Time) > deviceTime/2
}

// remember makes the device of a request one that signed in to the account. It
// allows nothing: only its wrong passwords are counted apart.
func (m *Manager) remember(c *gin.Context, u *User) {
	if _, fresh := m.device(c, u); fresh {
		return
	}
	base := Claims{Kind: u.kind(), Password: u.passwordVersion}
	base.Subject = u.ID
	raw, err := m.sign(base, TypeDevice, deviceTime, time.Now())
	if err != nil {
		return
	}
	http.SetCookie(c.Writer, &http.Cookie{
		Name: deviceCookie + u.ID, Value: raw, MaxAge: int(deviceTime.Seconds()),
		// The panel reaches this server under a path of its own, below /api too.
		Path: "/api", HttpOnly: true, SameSite: http.SameSiteStrictMode,
		Secure: strings.HasPrefix(c.GetHeader("X-Forwarded-Proto"), "https"),
	})
}

// welcome answers with a session for who has shown everything the account asks
// for.
func (m *Manager) welcome(c *gin.Context, status int, u *User) {
	pair, err := m.GenerateUserToken(u)
	if err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
		return
	}
	m.remember(c, u)
	c.JSON(status, tokenResponse(pair, u))
}

// askCode answers who has shown the password of an account with a second step:
// with a ticket for POST /auth/login/code.
func (m *Manager) askCode(c *gin.Context, u *User) {
	base := Claims{Kind: u.kind(), Password: u.passwordVersion}
	base.Subject = u.ID
	ticket, err := m.sign(base, TypeTicket, ticketTime, time.Now())
	if err != nil {
		c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
		return
	}
	c.JSON(http.StatusAccepted, gin.H{"two_factor": true, "ticket": ticket, "expires_in": int(ticketTime.Seconds())})
}

// ticketOwner returns the account a ticket is of.
func (s *signIns) ticketOwner(ticket string) (*User, bool) {
	claims, err := s.m.parse(ticket)
	if err != nil || claims.Type != TypeTicket {
		return nil, false
	}
	return s.users.current(claims)
}

// checkCode takes a code of the account's second step. It answers the request
// when it is refused.
func (s *signIns) checkCode(c *gin.Context, u *User, code string) bool {
	key := u.ID + "|" + strconv.Itoa(u.passwordVersion)
	if s.codes.Blocked(key) || !s.allCodes.Take(u.ID) || !s.codes.Take(key) {
		c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many wrong codes, try again tomorrow", "code": "too_many_codes"})
		return false
	}
	ok, err := s.users.useCode(u.ID, code)
	if err != nil {
		s.log.Errorw("Could not save that a sign-in code was used", "account", u.ID, "error", err)
	}
	if !ok {
		s.log.Warnw("Wrong two-step sign-in code", "account", u.ID, "ip", c.ClientIP())
		if s.codes.Blocked(key) || s.allCodes.Blocked(u.ID) {
			s.log.Warnw("Too many wrong codes: none is taken for a day", "account", u.ID)
			s.tell(u, "codes", codesGuessedMail)
		}
		c.JSON(http.StatusBadRequest, gin.H{"error": errBadCode.Error(), "code": "bad_code"})
		return false
	}
	s.codes.Undo(key)
	s.allCodes.Undo(u.ID)
	return true
}

// tell mails the owner of an account that somebody else may be at it.
func (s *signIns) tell(u *User, what string, mail func() (subject, text string)) {
	if u.Unverified || !s.told.Take(u.ID+"|"+what) {
		return
	}
	subject, text := mail()
	s.mail.later(s.log, u.Email, subject, text)
}

func (s *signIns) twoFactorChanged(u *User) { s.mail.twoFactorChanged(s.log, u) }

func (send Mail) twoFactorChanged(log *zap.SugaredLogger, u *User) {
	if !u.Unverified {
		subject, text := twoFactorMail(u.TwoFactor)
		send.later(log, u.Email, subject, text)
	}
}

func passwordGuessedMail() (subject, text string) {
	return "Uzak Ekran hesabınıza yanlış şifreyle girilmeye çalışılıyor",
		"Merhaba,\n\nUzak Ekran hesabınız için son 24 saatte çok sayıda yanlış şifre denendi. Bu yüzden yeni cihazlardan bir süre giriş yapılamayabilir.\n\nDeneyen siz değilseniz şifreniz bulunmuş değil. Kolay ya da başka yerde de kullandığınız bir şifreyse değiştirin; panelde Ayarlar'dan iki adımlı girişi de açabilirsiniz." + signature
}

func codesGuessedMail() (subject, text string) {
	return "Uzak Ekran şifrenizi başkası biliyor olabilir",
		"Merhaba,\n\nSon 24 saatte Uzak Ekran hesabınızın şifresi doğru girildi, ama iki adımlı giriş kodu çok kez yanlış yazıldı. Hesabınıza girilmedi.\n\nBunu siz yapmadıysanız şifrenizi hemen değiştirin." + signature
}

// RegisterUserRoutes mounts, for anybody:
//
//	POST /auth/login       {email, password}
//	POST /auth/login/code  {ticket, code}
//	POST /auth/refresh     {refresh_token}
//
// and /auth/me, /auth/two-factor and /auth/account (leave.go) for who is signed in. Signing in to an
// account with a second step answers 202 {two_factor, ticket}; the ticket and a
// code then get the session.
func RegisterUserRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, o SignInOptions) {
	s := &signIns{
		m: m, users: users, mail: o.Mail, log: o.Log,
		companies: o.Companies, removed: o.Removed, computers: o.Computers,
		// All sign-ins of one address, whatever the email and however they end: each
		// costs a password hash, and one address could otherwise try a common
		// password on everybody. A known device counts by itself, so that nobody
		// else at its address can keep it out.
		perAddress: limit.New(maxSignInsPerAddress, 15*time.Minute),
		atOnce:     limit.New(triesAtOnce, 15*time.Minute),
		perDay:     limit.New(triesPerDay, 24*time.Hour),
		known:      limit.New(knownPerDay, 24*time.Hour),
		codes:      limit.New(codesPerDay, 24*time.Hour),
		allCodes:   limit.New(codesInAll, 24*time.Hour),
		told:       limit.New(1, 24*time.Hour),
	}
	g.POST("/auth/login", s.login)
	g.POST("/auth/login/code", s.loginCode)
	g.POST("/auth/refresh", s.refresh)
	g.GET("/auth/me", m.GinMiddleware(), RequireKind(KindUser, KindMeeting), func(c *gin.Context) {
		u, ok := users.Get(c.GetString(CtxUserID))
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
			return
		}
		c.JSON(http.StatusOK, gin.H{"user": u})
	})
	s.twoFactorRoutes(g)
	s.leaveRoutes(g)
}

func (s *signIns) login(c *gin.Context) {
	var req struct {
		Email    string `json:"email" binding:"required"`
		Password string `json:"password" binding:"required"`
	}
	if err := c.ShouldBindJSON(&req); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": "email and password are required"})
		return
	}
	if len(req.Email) > maxEmail {
		c.JSON(http.StatusUnauthorized, gin.H{"error": ErrBadCredentials.Error()})
		return
	}
	email, place := normalizeEmail(req.Email), limit.Address(c.ClientIP())
	// An email without an account is counted, and refused, like any other.
	visitor, everybody := place+"|"+email, "email|"+email
	owner, exists := s.users.byAddress(email)
	known := false
	if exists {
		if id, _ := s.m.device(c, owner); id != "" {
			known, place = true, "device|"+id
			visitor, everybody = place, place
		}
	}
	usedUp := func() bool { return s.perDay.Blocked(everybody) || known && s.known.Blocked(owner.ID) }
	if usedUp() {
		c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many failed attempts today", "code": "too_many_today"})
		return
	}
	// Counted before the password is looked at and taken back when it is right:
	// many tries at once get no more than the limits.
	if s.atOnce.Blocked(visitor) || !s.perAddress.Take(place) || !s.atOnce.Take(visitor) || !s.perDay.Take(everybody) || known && !s.known.Take(owner.ID) {
		c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many failed attempts, try again later", "code": "too_many_tries"})
		return
	}
	u, err := s.users.Authenticate(req.Email, req.Password)
	if err != nil {
		s.log.Warnw("Login failed", "email", email, "ip", c.ClientIP(), "known device", known)
		if usedUp() {
			s.log.Warnw("Too many wrong passwords: no more are taken for a day", "email", email, "known device", known)
			if exists && (!known || s.known.Blocked(owner.ID)) {
				s.tell(owner, "password", passwordGuessedMail)
			}
		}
		c.JSON(http.StatusUnauthorized, gin.H{"error": ErrBadCredentials.Error()})
		return
	}
	s.perDay.Undo(everybody)
	if known {
		s.known.Undo(owner.ID)
	}
	if u.second != nil {
		s.atOnce.Undo(visitor)
		s.log.Infow("Password right, code asked for", "user", u.ID, "ip", c.ClientIP())
		s.m.askCode(c, u)
		return
	}
	s.atOnce.Reset(visitor)
	s.log.Infow("Login succeeded", "user", u.ID, "ip", c.ClientIP())
	s.m.welcome(c, http.StatusOK, u)
}

func (s *signIns) loginCode(c *gin.Context) {
	var req struct {
		Ticket string `json:"ticket" binding:"required"`
		Code   string `json:"code" binding:"required"`
	}
	if err := c.ShouldBindJSON(&req); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": "ticket and code are required", "code": "bad_request"})
		return
	}
	u, ok := s.ticketOwner(req.Ticket)
	if !ok {
		c.JSON(http.StatusGone, gin.H{"error": "sign in again", "code": "ticket_expired"})
		return
	}
	// Somebody may have turned the second step off meanwhile.
	if u.second != nil && !s.checkCode(c, u, req.Code) {
		return
	}
	s.log.Infow("Login succeeded", "user", u.ID, "ip", c.ClientIP(), "two-step", u.second != nil)
	s.m.welcome(c, http.StatusOK, u)
}

func (s *signIns) refresh(c *gin.Context) {
	var req struct {
		RefreshToken string `json:"refresh_token" binding:"required"`
	}
	if err := c.ShouldBindJSON(&req); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": "refresh_token is required"})
		return
	}
	claims, err := s.m.ValidateRefreshToken(req.RefreshToken)
	if err != nil {
		c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
		return
	}
	switch claims.Kind {
	case KindUser, KindMeeting:
		// The user must still exist, with the password they signed in with.
		u, ok := s.users.current(claims)
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
			return
		}
		s.m.welcome(c, http.StatusOK, u)
	case KindNode:
		access, refresh, err := s.m.RefreshToken(req.RefreshToken)
		if errors.Is(err, ErrInvalidToken) {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
			return
		}
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}
		c.JSON(http.StatusOK, gin.H{"node_id": claims.NodeID, "access_token": access, "refresh_token": refresh, "token_type": "Bearer", "expires_in": int64(s.m.tokenTTL.Seconds())})
	default:
		c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
	}
}
