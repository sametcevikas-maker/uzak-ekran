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
	"uzek.local/control-plane/internal/limit"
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
	Builtin   bool       `json:"builtin"`
	CreatedBy string     `json:"created_by,omitempty"`
	CreatedAt *time.Time `json:"created_at,omitempty"`
	Phone     string     `json:"phone,omitempty"`
	// Unverified: the account was made without showing that the email is theirs.
	Unverified   bool `json:"unverified,omitempty"`
	passwordHash []byte
	// passwordVersion grows with every new password, which ends the sessions
	// from before it.
	passwordVersion int
	// TwoFactor: signing in takes a code besides the password (twofactor.go).
	TwoFactor bool `json:"two_factor"`
	second    *twoFactor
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
	// secondOf holds the saved second steps of accounts that are not here: a
	// built-in one may come back with the server's settings.
	secondOf map[string]twoFactor
	// wrongOwn counts the wrong passwords of who is signed in already.
	wrongOwn *limit.Limiter
}

// dummyHash is compared against when the email is unknown, so a missing
// account takes as long to reject as a wrong password.
var dummyHash, _ = bcrypt.GenerateFromPassword([]byte("uzek-dummy-password"), passwordCost)

func normalizeEmail(e string) string { return strings.ToLower(strings.TrimSpace(e)) }

func userID(email string) string {
	sum := sha256.Sum256([]byte(email))
	return "u_" + hex.EncodeToString(sum[:8])
}

// passwordCost is bcrypt's; the same for everybody, so that the time a refusal
// takes does not tell which emails have an account. Only the tests lower it.
var passwordCost = 12

// HashPassword returns a bcrypt hash suitable for auth.users[].password_hash.
func HashPassword(password string) (string, error) {
	if len(password) < 8 {
		return "", errors.New("password must be at least 8 characters")
	}
	h, err := bcrypt.GenerateFromPassword([]byte(password), passwordCost)
	return string(h), err
}

// NewUserStore loads users from config. bootstrapEmail/bootstrapPassword,
// when both set, add (or override) one admin user with a plain password that
// is hashed in memory at startup.
func NewUserStore(users []config.UserConfig, bootstrapEmail, bootstrapPassword string, log *zap.SugaredLogger) (*UserStore, error) {
	s := &UserStore{byEmail: map[string]*User{}, byID: map[string]*User{}, wrongOwn: limit.New(triesAtOnce, 15*time.Minute)}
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

// current returns the account of a token, unless its password has changed since.
func (s *UserStore) current(c *Claims) (*User, bool) {
	u, ok := s.Get(c.Subject)
	if !ok || u.passwordVersion != c.Password {
		return nil, false
	}
	return u, true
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

// checkOwnPassword asks who is signed in for the password again, before the
// account changes. It answers the request when it is refused.
func (s *UserStore) checkOwnPassword(c *gin.Context, u *User, password string) bool {
	if !s.wrongOwn.Take(u.ID) {
		c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many failed attempts, try again later", "code": "too_many_tries"})
		return false
	}
	if bcrypt.CompareHashAndPassword(u.passwordHash, []byte(password)) != nil {
		c.JSON(http.StatusForbidden, gin.H{"error": "the current password is wrong", "code": "wrong_password"})
		return false
	}
	s.wrongOwn.Reset(u.ID)
	return true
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
