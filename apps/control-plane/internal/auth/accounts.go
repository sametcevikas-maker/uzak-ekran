package auth

// Panel accounts added from the panel. Accounts from config (auth.users) and
// from UZEK_ADMIN_EMAIL are "built-in": they are the only ones that can be
// missing from the database, and the panel cannot delete them.

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/mail"
	"sort"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
)

const (
	// accountsKey is the settings row that holds the panel-added accounts. A
	// settings row and not a table of its own, so that a control plane from
	// before this feature still opens the database after a rollback.
	accountsKey = "panel_users"

	// maxAccounts bounds the accounts added from the panel.
	maxAccounts = 20

	// RoleAdmin accounts may add and delete panel accounts.
	RoleAdmin = "admin"
	// RoleMember is the role of accounts added from the panel.
	RoleMember = "member"

	// bcrypt looks at no more than this many bytes.
	maxPasswordBytes = 72
)

var (
	ErrNoStorage    = errors.New("accounts need persistent storage (storage.path)")
	ErrEmailTaken   = errors.New("an account with this email already exists")
	ErrInvalidEmail = errors.New("not a valid email address")
	ErrBadPassword  = errors.New("password must be 8 to 72 bytes long")
	ErrTooMany      = errors.New("too many accounts")
	ErrNotFound     = errors.New("account not found")
	ErrBuiltin      = errors.New("this account is defined on the server and cannot be deleted here")
)

// SettingsStore is where panel-added accounts are kept (internal/store).
type SettingsStore interface {
	GetSetting(key string) (string, bool, error)
	SetSetting(key, value string) error
}

type savedAccount struct {
	ID           string    `json:"id"`
	Email        string    `json:"email"`
	PasswordHash string    `json:"password_hash"`
	CreatedBy    string    `json:"created_by,omitempty"`
	CreatedAt    time.Time `json:"created_at"`
}

// Load reads the accounts saved from the panel and keeps settings for later
// changes. On an error nothing is kept, so that a list that cannot be read is
// never overwritten. A saved account whose email is also built in is ignored.
func (s *UserStore) Load(settings SettingsStore, log *zap.SugaredLogger) (int, error) {
	raw, found, err := settings.GetSetting(accountsKey)
	if err != nil {
		return 0, err
	}
	var saved []savedAccount
	if found {
		if err := json.Unmarshal([]byte(raw), &saved); err != nil {
			return 0, fmt.Errorf("saved accounts: %w", err)
		}
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	s.settings = settings
	n := 0
	for _, a := range saved {
		email := normalizeEmail(a.Email)
		if _, taken := s.byEmail[email]; taken || email == "" || a.ID == "" {
			log.Warnw("Saved panel account ignored", "email", email)
			continue
		}
		s.add(&User{
			ID: a.ID, Email: email, Name: email, Role: RoleMember,
			CreatedBy: a.CreatedBy, CreatedAt: &a.CreatedAt, passwordHash: []byte(a.PasswordHash),
		})
		n++
	}
	return n, nil
}

// save writes the panel-added accounts; the caller holds s.mu.
func (s *UserStore) save() error {
	saved := []savedAccount{}
	for _, u := range s.byID {
		if u.Builtin {
			continue
		}
		a := savedAccount{ID: u.ID, Email: u.Email, PasswordHash: string(u.passwordHash), CreatedBy: u.CreatedBy}
		if u.CreatedAt != nil {
			a.CreatedAt = *u.CreatedAt
		}
		saved = append(saved, a)
	}
	sort.Slice(saved, func(i, j int) bool { return saved[i].Email < saved[j].Email })
	raw, err := json.Marshal(saved)
	if err != nil {
		return err
	}
	return s.settings.SetSetting(accountsKey, string(raw))
}

// CanStore reports whether accounts can be added and deleted.
func (s *UserStore) CanStore() bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings != nil
}

// List returns every account: built-in ones first, then by email.
func (s *UserStore) List() []*User {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]*User, 0, len(s.byID))
	for _, u := range s.byID {
		out = append(out, u)
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].Builtin != out[j].Builtin {
			return out[i].Builtin
		}
		return out[i].Email < out[j].Email
	})
	return out
}

// Add creates an account. Its ID is random, not derived from the email, so
// tokens of a deleted account stay dead when the email is added again.
func (s *UserStore) Add(email, password, createdBy string) (*User, error) {
	email = normalizeEmail(email)
	if addr, err := mail.ParseAddress(email); err != nil || addr.Address != email || len(email) > 254 {
		return nil, ErrInvalidEmail
	}
	if len(password) < 8 || len(password) > maxPasswordBytes {
		return nil, ErrBadPassword
	}
	hash, err := HashPassword(password) // slow on purpose: outside the lock
	if err != nil {
		return nil, err
	}
	id := make([]byte, 8)
	if _, err := rand.Read(id); err != nil {
		return nil, err
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	if s.settings == nil {
		return nil, ErrNoStorage
	}
	if _, taken := s.byEmail[email]; taken {
		return nil, ErrEmailTaken
	}
	added := 0
	for _, u := range s.byID {
		if !u.Builtin {
			added++
		}
	}
	if added >= maxAccounts {
		return nil, ErrTooMany
	}
	now := time.Now().UTC()
	u := &User{
		ID: "u_" + hex.EncodeToString(id), Email: email, Name: email, Role: RoleMember,
		CreatedBy: createdBy, CreatedAt: &now, passwordHash: []byte(hash),
	}
	s.add(u)
	if err := s.save(); err != nil {
		delete(s.byEmail, u.Email)
		delete(s.byID, u.ID)
		return nil, fmt.Errorf("saving accounts: %w", err)
	}
	return u, nil
}

// Remove deletes a panel-added account.
func (s *UserStore) Remove(id string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	u, ok := s.byID[id]
	if !ok {
		return ErrNotFound
	}
	if u.Builtin {
		return ErrBuiltin
	}
	if s.settings == nil {
		return ErrNoStorage
	}
	delete(s.byEmail, u.Email)
	delete(s.byID, u.ID)
	if err := s.save(); err != nil {
		s.add(u)
		return fmt.Errorf("saving accounts: %w", err)
	}
	return nil
}

// RegisterAccountRoutes mounts /auth/users on the given group. Every signed-in
// user may list the accounts; only admins may add or delete them. removed is
// called after an account was deleted (to close its open connections).
func RegisterAccountRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, removed func(userID string), log *zap.SugaredLogger) {
	r := g.Group("/auth/users", m.GinMiddleware(), RequireKind(KindUser))

	// caller is the signed-in account as the store knows it now, not as the
	// token described it.
	caller := func(c *gin.Context) (*User, bool) {
		v, _ := c.Get(CtxClaims)
		u, ok := users.Get(v.(*Claims).Subject)
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
		}
		return u, ok
	}
	admin := func(c *gin.Context) (*User, bool) {
		u, ok := caller(c)
		if ok && u.Role != RoleAdmin {
			c.JSON(http.StatusForbidden, gin.H{"error": "only an admin may manage accounts", "code": "not_admin"})
			return nil, false
		}
		return u, ok
	}
	fail := func(c *gin.Context, err error) {
		status, code := http.StatusInternalServerError, "storage"
		switch {
		case errors.Is(err, ErrNoStorage):
			status, code = http.StatusConflict, "storage_required"
		case errors.Is(err, ErrEmailTaken):
			status, code = http.StatusConflict, "email_taken"
		case errors.Is(err, ErrInvalidEmail):
			status, code = http.StatusBadRequest, "invalid_email"
		case errors.Is(err, ErrBadPassword):
			status, code = http.StatusBadRequest, "bad_password"
		case errors.Is(err, ErrTooMany):
			status, code = http.StatusConflict, "too_many"
		case errors.Is(err, ErrNotFound):
			status, code = http.StatusNotFound, "account_not_found"
		case errors.Is(err, ErrBuiltin):
			status, code = http.StatusConflict, "builtin_account"
		default:
			log.Errorw("Account change failed", "error", err)
			c.JSON(status, gin.H{"error": "database error", "code": code})
			return
		}
		c.JSON(status, gin.H{"error": err.Error(), "code": code})
	}

	r.GET("", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		c.JSON(http.StatusOK, gin.H{"users": users.List(), "can_manage": u.Role == RoleAdmin, "available": users.CanStore()})
	})

	r.POST("", func(c *gin.Context) {
		by, ok := admin(c)
		if !ok {
			return
		}
		var req struct {
			Email    string `json:"email" binding:"required"`
			Password string `json:"password" binding:"required"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "email and password are required"})
			return
		}
		u, err := users.Add(req.Email, req.Password, by.Email)
		if err != nil {
			fail(c, err)
			return
		}
		log.Infow("Panel account added", "account", u.ID, "by", by.ID)
		c.JSON(http.StatusCreated, gin.H{"user": u})
	})

	r.DELETE("/:id", func(c *gin.Context) {
		by, ok := admin(c)
		if !ok {
			return
		}
		id := c.Param("id")
		if err := users.Remove(id); err != nil {
			fail(c, err)
			return
		}
		if removed != nil {
			removed(id)
		}
		log.Infow("Panel account deleted", "account", id, "by", by.ID)
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})
}
