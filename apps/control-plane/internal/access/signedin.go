package access

import (
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"sync"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/node"
)

// signedInKey is the settings row that says who is signed in where. Not a
// table: an older control plane must still open the database.
const signedInKey = "signed_in"

// SignedIn remembers which account is signed in in the program's window on
// each computer (ADR-016). People see it beside the computer's name; it gives
// nobody any rights.
type SignedIn struct {
	guard    *Guard
	settings auth.SettingsStore // nil: remembered until the server stops
	now      func() time.Time

	mu       sync.Mutex
	accounts map[string]string // node ID to account ID; replaced, never changed in place
}

// NewSignedIn reads what was saved. settings may be nil.
func NewSignedIn(guard *Guard, settings auth.SettingsStore) (*SignedIn, error) {
	s := &SignedIn{guard: guard, settings: settings, now: time.Now, accounts: map[string]string{}}
	if settings == nil {
		return s, nil
	}
	raw, found, err := settings.GetSetting(signedInKey)
	if err == nil && found {
		err = json.Unmarshal([]byte(raw), &s.accounts)
	}
	if err != nil {
		return s, fmt.Errorf("who is signed in where: %w", err)
	}
	return s, nil
}

// Of returns who is signed in on a computer, for the caller of a request: an
// account of another company is only shown to who runs the server.
func (s *SignedIn) Of(c *gin.Context, nodeID string) *node.SignedIn {
	s.mu.Lock()
	id := s.accounts[nodeID]
	s.mu.Unlock()
	u, ok := s.guard.Users.Get(id)
	by, ok2 := s.guard.User(c)
	if !ok || !ok2 || by.Company != u.Company && !by.Operator() {
		return nil
	}
	out := &node.SignedIn{Email: u.Email}
	if u.Name != u.Email {
		out.Name = u.Name
	}
	return out
}

// set puts an account on a computer, "" for none. only, when not empty, is the
// account that has to be there now. Accounts that are gone are dropped.
func (s *SignedIn) set(nodeID, account, only string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if now := s.accounts[nodeID]; now == account || only != "" && now != only {
		return nil
	}
	next := maps.Clone(s.accounts)
	next[nodeID] = account
	maps.DeleteFunc(next, func(_, account string) bool { _, ok := s.guard.Users.Get(account); return !ok })
	if s.settings != nil {
		raw, err := json.Marshal(next)
		if err != nil {
			return err
		}
		if err := s.settings.SetSettings(map[string]string{signedInKey: string(raw)}); err != nil {
			return fmt.Errorf("saving who is signed in: %w", err)
		}
	}
	s.accounts = next
	return nil
}

// Forget drops a computer that was deleted.
func (s *SignedIn) Forget(nodeID string) {
	if err := s.set(nodeID, "", ""); err != nil {
		s.guard.Log.Errorw("Could not forget who was signed in on a computer", "nodeID", nodeID, "error", err)
	}
}

// RegisterRoutes mounts on users, a group that only lets panel users in:
//
//	PUT    /nodes/:id/account    {at, signature}: the caller is signed in there
//	DELETE /nodes/:id/account    no longer
//
// Whoever sits at a computer need not be allowed to connect to it, so what
// counts is the signature its agent gave the window (node.WindowSignedMessage).
func (s *SignedIn) RegisterRoutes(users gin.IRouter) {
	save := func(c *gin.Context, account, only string) {
		if err := s.set(c.Param("id"), account, only); err != nil {
			s.guard.Log.Errorw("Who is signed in was not saved", "error", err)
			refuse(c, http.StatusInternalServerError, "storage", "database error")
			return
		}
		c.JSON(http.StatusOK, gin.H{"ok": true})
	}

	users.PUT("/nodes/:id/account", func(c *gin.Context) {
		var req struct {
			At        int64  `json:"at"`
			Signature string `json:"signature"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			refuse(c, http.StatusBadRequest, "bad_request", "invalid request body")
			return
		}
		u, ok := s.guard.User(c)
		if !ok {
			refuse(c, http.StatusUnauthorized, "unknown_user", "user no longer exists")
			return
		}
		switch err := s.guard.Nodes.VerifyWindowSignature(c.Param("id"), req.At, req.Signature, s.now()); {
		case errors.Is(err, node.ErrNodeNotFound), errors.Is(err, node.ErrBadSignature):
			// One answer for both: this is no way to find out which computers exist.
			refuse(c, http.StatusForbidden, "bad_signature", node.ErrBadSignature.Error())
		case err != nil:
			refuse(c, http.StatusForbidden, "stale_signature", err.Error())
		default:
			save(c, u.ID, "")
		}
	})

	users.DELETE("/nodes/:id/account", func(c *gin.Context) {
		u, ok := s.guard.User(c)
		if !ok {
			refuse(c, http.StatusUnauthorized, "unknown_user", "user no longer exists")
			return
		}
		save(c, "", u.ID)
	})
}
