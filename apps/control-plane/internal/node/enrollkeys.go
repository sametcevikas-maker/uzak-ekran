package node

import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"net/http"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/limit"
)

// One-time enrollment keys (ADR-006). A panel user creates one for one new
// computer; it enrolls that computer and then, or when it expires, is worth
// nothing. Only its SHA-256 is stored: the key has 125 random bits, so a
// slow password hash would add nothing.

// EnrollmentKey is what is kept about a one-time key. The key itself is
// shown once, when it is created.
type EnrollmentKey struct {
	ID        string     `json:"id"`
	Label     string     `json:"label"`
	CreatedBy string     `json:"created_by"`
	CreatedAt time.Time  `json:"created_at"`
	ExpiresAt time.Time  `json:"expires_at"`
	UsedAt    *time.Time `json:"used_at"`
	UsedBy    string     `json:"used_by"` // node ID
	RevokedAt *time.Time `json:"revoked_at"`
}

// States of a one-time key; all but KeyActive are also the "reason" a
// registration with it is refused.
const (
	KeyActive  = "active"
	KeyUsed    = "used"
	KeyExpired = "expired"
	KeyRevoked = "revoked"
)

// Status returns the key's state at now.
func (k EnrollmentKey) Status(now time.Time) string {
	switch {
	case k.UsedAt != nil:
		return KeyUsed
	case k.RevokedAt != nil:
		return KeyRevoked
	case !now.Before(k.ExpiresAt):
		return KeyExpired
	}
	return KeyActive
}

// Limits for a new key.
const (
	DefaultKeyTTL  = 24 * time.Hour
	MinKeyTTL      = 5 * time.Minute
	MaxKeyTTL      = 30 * 24 * time.Hour
	maxKeyLabelLen = 100
	// KeyHistory is how long after its expiry a key stays in the list.
	KeyHistory = 90 * 24 * time.Hour
	// keysPerDay is how many keys a company of somebody who signed up makes.
	keysPerDay = 30
)

var (
	// ErrStorageRequired: one-time keys need storage.path. In memory, a
	// restart would forget the node, and with it the reason to let it back in.
	ErrStorageRequired = errors.New("one-time enrollment keys need persistent storage (storage.path / UZEK_DB_PATH)")
	// ErrKeyNotFound: no one-time key has this ID.
	ErrKeyNotFound = errors.New("enrollment key not found")
	// ErrKeyNotUsable: the key was used, revoked or expired in the meantime.
	ErrKeyNotUsable = errors.New("enrollment key is no longer usable")
	// ErrBadKeyRequest: label or lifetime out of range.
	ErrBadKeyRequest = fmt.Errorf("label must be at most %d characters and the lifetime %s to %s", maxKeyLabelLen, MinKeyTTL, MaxKeyTTL)
)

// Keys look like UZK-7K2QD-0M9XV-R4T8B-HJ3WC-5NPEA: 25 Crockford base32
// characters. The alphabet has no I, L, O or U, so a key can be read off one
// screen and typed on another, and nothing but a key starts with UZK.
const (
	keyPrefix    = "UZK"
	keyAlphabet  = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
	keyChars     = 25
	keyGroupSize = 5
)

func newOneTimeKey() (string, error) {
	buf := make([]byte, keyChars)
	if _, err := rand.Read(buf); err != nil {
		return "", err
	}
	var b strings.Builder
	b.WriteString(keyPrefix)
	for i, c := range buf {
		if i%keyGroupSize == 0 {
			b.WriteByte('-')
		}
		b.WriteByte(keyAlphabet[c&31]) // 256 is a multiple of 32: no bias
	}
	return b.String(), nil
}

// hashOneTimeKey returns the stored form of a typed key: case, spaces and
// dashes do not matter, and O, I and L count as 0, 1 and 1. False when s is
// not shaped like a one-time key.
func hashOneTimeKey(s string) (string, bool) {
	s = strings.NewReplacer("-", "", " ", "").Replace(strings.ToUpper(s))
	s, ok := strings.CutPrefix(s, keyPrefix)
	if !ok || len(s) != keyChars {
		return "", false
	}
	s = strings.NewReplacer("O", "0", "I", "1", "L", "1").Replace(s)
	if strings.Trim(s, keyAlphabet) != "" {
		return "", false
	}
	sum := sha256.Sum256([]byte(s))
	return hex.EncodeToString(sum[:]), true
}

// CreateKey makes a one-time key valid for ttl (0: DefaultKeyTTL); the
// computer that uses it joins company. The first result is the key, which
// cannot be recovered later.
func (r *Registry) CreateKey(label, by, company string, ttl time.Duration) (string, EnrollmentKey, error) {
	store := r.persister()
	if store == nil {
		return "", EnrollmentKey{}, ErrStorageRequired
	}
	if ttl == 0 {
		ttl = DefaultKeyTTL
	}
	label = strings.TrimSpace(label)
	if ttl < MinKeyTTL || ttl > MaxKeyTTL || utf8.RuneCountInString(label) > maxKeyLabelLen {
		return "", EnrollmentKey{}, ErrBadKeyRequest
	}
	r.mu.RLock()
	full := r.fullLocked(company)
	r.mu.RUnlock()
	if full {
		return "", EnrollmentKey{}, ErrTooManyNodes // the key would be of no use
	}
	key, err := newOneTimeKey()
	if err != nil {
		return "", EnrollmentKey{}, err
	}
	hash, ok := hashOneTimeKey(key)
	if !ok {
		return "", EnrollmentKey{}, errors.New("generated an invalid enrollment key")
	}
	id := make([]byte, 8)
	if _, err := rand.Read(id); err != nil {
		return "", EnrollmentKey{}, err
	}
	now := r.now()
	k := EnrollmentKey{ID: hex.EncodeToString(id), Label: label, CreatedBy: by, CreatedAt: now, ExpiresAt: now.Add(ttl)}
	if err := r.placeKey(store, k.ID, company); err != nil {
		return "", EnrollmentKey{}, err
	}
	if err := store.CreateEnrollmentKey(k, hash); err != nil {
		return "", EnrollmentKey{}, err
	}
	r.log.Infow("One-time enrollment key created", "keyID", k.ID, "label", label, "by", by, "expires", k.ExpiresAt)
	return key, k, nil
}

// placeKey says which company a key about to be created belongs to, and
// forgets that of keys that are no longer stored.
func (r *Registry) placeKey(store Persister, id, company string) error {
	if company == companies.Main {
		return nil // what a key without an entry belongs to
	}
	keys, err := store.EnrollmentKeys()
	if err != nil {
		return err
	}
	known := make([]string, 0, len(keys))
	for _, k := range keys {
		known = append(known, k.ID)
	}
	return r.companies.PlaceKey(id, company, known)
}

// Keys lists the one-time keys, newest first.
func (r *Registry) Keys() ([]EnrollmentKey, error) {
	store := r.persister()
	if store == nil {
		return nil, nil
	}
	return store.EnrollmentKeys()
}

// RevokeKey makes an unused key unusable and returns its final state. A key
// that was already used stays as it is.
func (r *Registry) RevokeKey(id, by string) (EnrollmentKey, error) {
	store := r.persister()
	if store == nil {
		return EnrollmentKey{}, ErrKeyNotFound
	}
	k, err := store.RevokeEnrollmentKey(id, r.now())
	if err == nil && k.UsedAt == nil {
		r.log.Infow("One-time enrollment key revoked", "keyID", id, "by", by)
	}
	return k, err
}

type keyJSON struct {
	EnrollmentKey
	Status  string `json:"status"`
	Company string `json:"company"`
}

type blockedJSON struct {
	BlockedNode
	Company string `json:"company"`
}

// Caller is who manages computers through the API: a panel user, for one
// company or for all of them.
type Caller struct {
	Email string
	// Company is the caller's own.
	Company string
	// Others says which other companies the caller manages; nil means none.
	Others func(company string) bool
}

// Manages reports whether the caller manages a company's computers.
func (c Caller) Manages(company string) bool {
	return c.Company == company || c.Others != nil && c.Others(company)
}

func userEmail(c *gin.Context) string {
	v, _ := c.Get(auth.CtxClaims)
	if claims, ok := v.(*auth.Claims); ok {
		return claims.Email
	}
	return ""
}

// RegisterEnrollmentRoutes mounts the enrollment management API on g, a group
// that only lets managers in; each sees the companies caller says:
//
//	GET    /enrollment-keys      one-time keys and the enrollment mode
//	POST   /enrollment-keys      {label, expires_in (seconds), company} -> the key, once
//	DELETE /enrollment-keys/:id  revoke an unused key
//	GET    /blocked-nodes        computers deleted in the panel
//	DELETE /blocked-nodes/:id    let one enroll again
//
// mode is config.EnrollmentMode, shown in the panel.
func RegisterEnrollmentRoutes(g gin.IRoutes, registry *Registry, mode string, caller func(*gin.Context) Caller) {
	made := limit.New(keysPerDay, 24*time.Hour)
	storageError := func(c *gin.Context, what string, err error) {
		registry.log.Errorw(what, "error", err)
		c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
	}

	g.GET("/enrollment-keys", func(c *gin.Context) {
		keys, err := registry.Keys()
		if err != nil {
			storageError(c, "Listing enrollment keys failed", err)
			return
		}
		by := caller(c)
		out := make([]keyJSON, 0, len(keys))
		for _, k := range keys {
			if company := registry.companies.OfKey(k.ID); by.Manages(company) {
				out = append(out, keyJSON{k, k.Status(registry.now()), company})
			}
		}
		c.JSON(http.StatusOK, gin.H{"keys": out, "mode": mode, "available": registry.persister() != nil})
	})

	g.POST("/enrollment-keys", func(c *gin.Context) {
		var req struct {
			Label     string `json:"label"`
			ExpiresIn int64  `json:"expires_in"`
			// Company the computer joins; the caller's own when empty.
			Company string `json:"company"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
			return
		}
		// Checked in seconds: a huge value would overflow time.Duration.
		if req.ExpiresIn < 0 || req.ExpiresIn > int64(MaxKeyTTL/time.Second) {
			c.JSON(http.StatusBadRequest, gin.H{"error": ErrBadKeyRequest.Error(), "code": "bad_request"})
			return
		}
		by := caller(c)
		if req.Company == "" {
			req.Company = by.Company
		}
		if _, ok := registry.companies.Get(req.Company); !ok || !by.Manages(req.Company) {
			c.JSON(http.StatusNotFound, gin.H{"error": companies.ErrNotFound.Error(), "code": "company_not_found"})
			return
		}
		if registry.companies.SignedUp(req.Company) && !made.Take(req.Company) {
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many enrollment keys today", "code": "too_many_keys"})
			return
		}
		key, k, err := registry.CreateKey(req.Label, by.Email, req.Company, time.Duration(req.ExpiresIn)*time.Second)
		switch {
		case errors.Is(err, ErrStorageRequired):
			c.JSON(http.StatusConflict, gin.H{"error": err.Error(), "code": "storage_required"})
		case errors.Is(err, ErrTooManyNodes):
			// Not 409: to kur.ps1 that is a server without storage.
			c.JSON(http.StatusUnprocessableEntity, gin.H{"error": err.Error(), "code": "too_many_computers"})
		case errors.Is(err, ErrBadKeyRequest):
			c.JSON(http.StatusBadRequest, gin.H{"error": err.Error(), "code": "bad_request"})
		case err != nil:
			storageError(c, "Creating an enrollment key failed", err)
		default:
			c.Header("Cache-Control", "no-store")
			c.JSON(http.StatusCreated, gin.H{"key": key, "info": keyJSON{k, KeyActive, req.Company}})
		}
	})

	g.DELETE("/enrollment-keys/:id", func(c *gin.Context) {
		by, company := caller(c), registry.companies.OfKey(c.Param("id"))
		if !by.Manages(company) {
			c.JSON(http.StatusNotFound, gin.H{"error": ErrKeyNotFound.Error(), "code": "key_not_found"})
			return
		}
		k, err := registry.RevokeKey(c.Param("id"), by.Email)
		switch {
		case errors.Is(err, ErrKeyNotFound):
			c.JSON(http.StatusNotFound, gin.H{"error": err.Error(), "code": "key_not_found"})
		case err != nil:
			storageError(c, "Revoking an enrollment key failed", err)
		case k.UsedAt != nil:
			c.JSON(http.StatusConflict, gin.H{"error": "the key was already used; delete the computer instead", "code": "key_used"})
		default:
			c.JSON(http.StatusOK, keyJSON{k, k.Status(registry.now()), company})
		}
	})

	g.GET("/blocked-nodes", func(c *gin.Context) {
		by, out := caller(c), []blockedJSON{}
		for _, b := range registry.BlockedNodes() {
			if company := registry.companies.OfNode(b.PublicKey); by.Manages(company) {
				out = append(out, blockedJSON{b, company})
			}
		}
		c.JSON(http.StatusOK, gin.H{"nodes": out})
	})

	g.DELETE("/blocked-nodes/:id", func(c *gin.Context) {
		by := caller(c)
		company, blocked := registry.blockedCompany(c.Param("id"))
		if !blocked || !by.Manages(company) {
			c.JSON(http.StatusNotFound, gin.H{"error": "blocked computer not found", "code": "node_unknown"})
			return
		}
		err := registry.Unblock(c.Param("id"), by.Email)
		switch {
		case errors.Is(err, ErrNodeNotFound):
			c.JSON(http.StatusNotFound, gin.H{"error": "blocked computer not found", "code": "node_unknown"})
		case errors.Is(err, ErrTooManyNodes):
			c.JSON(http.StatusUnprocessableEntity, gin.H{"error": err.Error(), "code": "too_many_computers"})
		case err != nil:
			storageError(c, "Unblocking a node failed", err)
		default:
			c.JSON(http.StatusOK, gin.H{"status": "unblocked"})
		}
	})
}
