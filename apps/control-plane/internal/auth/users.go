package auth

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
	"golang.org/x/crypto/bcrypt"

	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/config"
)

var ErrBadCredentials = errors.New("invalid email or password")

// User is a person who can sign in to the panel.
type User struct {
	ID    string `json:"id"`
	Email string `json:"email"`
	Name  string `json:"name"`
	Role  string `json:"role"`
	// Company is the one the account belongs to (internal/companies).
	Company string `json:"company"`
	// AllComputers: the account may use every computer of its company, also
	// ones added later. Otherwise only those in Computers (node IDs).
	AllComputers bool     `json:"all_computers"`
	Computers    []string `json:"computers,omitempty"`
	// Builtin accounts come from config or the environment; the others were
	// added from the panel.
	Builtin      bool       `json:"builtin"`
	CreatedBy    string     `json:"created_by,omitempty"`
	CreatedAt    *time.Time `json:"created_at,omitempty"`
	passwordHash []byte
}

// DisplayName is what other people see: the name, or the part of the address
// before the @ for an account that has none.
func (u *User) DisplayName() string {
	if u.Name == u.Email {
		name, _, _ := strings.Cut(u.Email, "@")
		return name
	}
	return u.Name
}

// Operator reports whether the account runs the server: every company, the
// access rules, and the companies themselves.
func (u *User) Operator() bool { return u.Role == RoleAdmin }

// Manages reports whether the account manages a company's accounts and
// computers.
func (u *User) Manages(company string) bool {
	return u.Operator() || u.Role == RoleCompanyAdmin && u.Company == company
}

// MayUse reports whether the account may see and connect to a computer.
func (u *User) MayUse(nodeID, company string) bool {
	switch {
	case u.Role == RoleMeeting:
		return false
	case u.Manages(company):
		return true
	}
	return u.Company == company && (u.AllComputers || slices.Contains(u.Computers, nodeID))
}

// kind is the kind of token the account gets.
func (u *User) kind() string {
	if u.Role == RoleMeeting {
		return KindMeeting
	}
	return KindUser
}

// UserStore holds panel users: built-in ones from config and the environment,
// and the ones added from the panel (accounts.go).
type UserStore struct {
	mu      sync.RWMutex
	byEmail map[string]*User
	byID    map[string]*User
	// settings keeps the panel-added accounts; nil without storage.
	settings SettingsStore
}

// dummyHash is compared against when the email is unknown, so a missing
// account takes as long to reject as a wrong password.
var dummyHash, _ = bcrypt.GenerateFromPassword([]byte("uzek-dummy-password"), bcrypt.DefaultCost)

func normalizeEmail(e string) string { return strings.ToLower(strings.TrimSpace(e)) }

func userID(email string) string {
	sum := sha256.Sum256([]byte(email))
	return "u_" + hex.EncodeToString(sum[:8])
}

// HashPassword returns a bcrypt hash suitable for auth.users[].password_hash.
func HashPassword(password string) (string, error) {
	if len(password) < 8 {
		return "", errors.New("password must be at least 8 characters")
	}
	h, err := bcrypt.GenerateFromPassword([]byte(password), 12)
	return string(h), err
}

// NewUserStore loads users from config. bootstrapEmail/bootstrapPassword,
// when both set, add (or override) one admin user with a plain password that
// is hashed in memory at startup.
func NewUserStore(users []config.UserConfig, bootstrapEmail, bootstrapPassword string, log *zap.SugaredLogger) (*UserStore, error) {
	s := &UserStore{byEmail: map[string]*User{}, byID: map[string]*User{}}
	for i, uc := range users {
		email := normalizeEmail(uc.Email)
		if email == "" || uc.PasswordHash == "" {
			return nil, fmt.Errorf("auth.users[%d]: email and password_hash are required", i)
		}
		if _, err := bcrypt.Cost([]byte(uc.PasswordHash)); err != nil {
			return nil, fmt.Errorf("auth.users[%d] (%s): password_hash is not a bcrypt hash", i, email)
		}
		role := orDefault(uc.Role, RoleAdmin)
		s.add(&User{
			ID: userID(email), Email: email, Name: orDefault(uc.Name, email), Role: role,
			Company: companies.Main, AllComputers: role != RoleMeeting, Builtin: true, passwordHash: []byte(uc.PasswordHash),
		})
	}
	if bootstrapEmail != "" && bootstrapPassword != "" {
		h, err := HashPassword(bootstrapPassword)
		if err != nil {
			return nil, fmt.Errorf("UZEK_ADMIN_PASSWORD: %w", err)
		}
		email := normalizeEmail(bootstrapEmail)
		s.add(&User{ID: userID(email), Email: email, Name: email, Role: RoleAdmin, Company: companies.Main, AllComputers: true, Builtin: true, passwordHash: []byte(h)})
		log.Infow("Bootstrap admin user loaded from environment", "email", email)
	}
	if len(s.byEmail) == 0 {
		log.Warnw("No panel users configured: nobody can sign in. Set auth.users in config or UZEK_ADMIN_EMAIL/UZEK_ADMIN_PASSWORD.")
	}
	return s, nil
}

func orDefault(v, d string) string {
	if strings.TrimSpace(v) == "" {
		return d
	}
	return v
}

func (s *UserStore) add(u *User) {
	s.byEmail[u.Email] = u
	s.byID[u.ID] = u
}

// Get returns an account. Accounts are replaced when they change, never
// written to, so the caller may keep reading the one it got.
func (s *UserStore) Get(id string) (*User, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	u, ok := s.byID[id]
	return u, ok
}

// Kind returns the kind of token an account may use now, "" when there is no
// such account.
func (s *UserStore) Kind(id string) string {
	if u, ok := s.Get(id); ok {
		return u.kind()
	}
	return ""
}

// Authenticate checks an email/password pair in roughly constant time.
func (s *UserStore) Authenticate(email, password string) (*User, error) {
	s.mu.RLock()
	u, ok := s.byEmail[normalizeEmail(email)]
	s.mu.RUnlock()
	hash := dummyHash
	if ok {
		hash = u.passwordHash
	}
	if err := bcrypt.CompareHashAndPassword(hash, []byte(password)); err != nil || !ok {
		return nil, ErrBadCredentials
	}
	return u, nil
}

// ---- login rate limiting ----

// loginLimiter blocks a client IP + email after too many failed attempts.
type loginLimiter struct {
	mu       sync.Mutex
	failures map[string][]time.Time
	max      int
	window   time.Duration
}

func newLoginLimiter(max int, window time.Duration) *loginLimiter {
	return &loginLimiter{failures: map[string][]time.Time{}, max: max, window: window}
}

func (l *loginLimiter) recent(key string, now time.Time) []time.Time {
	kept := l.failures[key][:0]
	for _, t := range l.failures[key] {
		if now.Sub(t) < l.window {
			kept = append(kept, t)
		}
	}
	if len(kept) == 0 {
		delete(l.failures, key)
		return nil
	}
	l.failures[key] = kept
	return kept
}

func (l *loginLimiter) blocked(key string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	return len(l.recent(key, time.Now())) >= l.max
}

func (l *loginLimiter) fail(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	now := time.Now()
	l.failures[key] = append(l.recent(key, now), now)
}

func (l *loginLimiter) reset(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	delete(l.failures, key)
}

// ---- HTTP handlers ----

func tokenResponse(pair *TokenPair, u *User) gin.H {
	return gin.H{
		"access_token":  pair.AccessToken,
		"refresh_token": pair.RefreshToken,
		"token_type":    "Bearer",
		"expires_in":    pair.ExpiresIn,
		"user":          u,
	}
}

// RegisterUserRoutes mounts /auth/login, /auth/refresh (public) and
// /auth/me (needs a user access token) on the given group.
func RegisterUserRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, log *zap.SugaredLogger) {
	limiter := newLoginLimiter(5, 15*time.Minute)

	g.POST("/auth/login", func(c *gin.Context) {
		var req struct {
			Email    string `json:"email" binding:"required"`
			Password string `json:"password" binding:"required"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "email and password are required"})
			return
		}
		key := c.ClientIP() + "|" + normalizeEmail(req.Email)
		if limiter.blocked(key) {
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many failed attempts, try again later"})
			return
		}
		u, err := users.Authenticate(req.Email, req.Password)
		if err != nil {
			limiter.fail(key)
			log.Warnw("Login failed", "email", normalizeEmail(req.Email), "ip", c.ClientIP())
			c.JSON(http.StatusUnauthorized, gin.H{"error": ErrBadCredentials.Error()})
			return
		}
		limiter.reset(key)
		pair, err := m.GenerateUserToken(u)
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}
		log.Infow("Login succeeded", "user", u.ID, "ip", c.ClientIP())
		c.JSON(http.StatusOK, tokenResponse(pair, u))
	})

	g.POST("/auth/refresh", func(c *gin.Context) {
		var req struct {
			RefreshToken string `json:"refresh_token" binding:"required"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "refresh_token is required"})
			return
		}
		claims, err := m.ValidateRefreshToken(req.RefreshToken)
		if err != nil {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
			return
		}
		switch claims.Kind {
		case KindUser, KindMeeting:
			// The user must still exist (removed users cannot refresh).
			u, ok := users.Get(claims.Subject)
			if !ok {
				c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
				return
			}
			pair, err := m.GenerateUserToken(u)
			if err != nil {
				c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
				return
			}
			c.JSON(http.StatusOK, tokenResponse(pair, u))
		case KindNode:
			if m.nodeExists != nil && !m.nodeExists(claims.NodeID) {
				c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
				return
			}
			access, refresh, err := m.GenerateToken(claims.NodeID)
			if err != nil {
				c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
				return
			}
			c.JSON(http.StatusOK, gin.H{"node_id": claims.NodeID, "access_token": access, "refresh_token": refresh, "token_type": "Bearer", "expires_in": int64(m.tokenTTL.Seconds())})
		default:
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid refresh token"})
		}
	})

	g.GET("/auth/me", m.GinMiddleware(), RequireKind(KindUser, KindMeeting), func(c *gin.Context) {
		v, _ := c.Get(CtxClaims)
		claims := v.(*Claims)
		u, ok := users.Get(claims.Subject)
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
			return
		}
		c.JSON(http.StatusOK, gin.H{"user": u})
	})
}
