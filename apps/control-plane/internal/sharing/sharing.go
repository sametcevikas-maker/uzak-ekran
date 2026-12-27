// Package sharing keeps what lets people of different companies reach each
// other's computers (ADR-017): the numbers accounts and computers are known
// by, the requests for permission, and the permissions given. Who may give and
// use them is decided in internal/access.
package sharing

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"math/big"
	"slices"
	"strings"
	"sync"
	"time"
)

const (
	// settingsKey is the settings row all of it is in. A control plane from
	// before this feature does not read it: after a rollback nobody has access
	// to another company's computers.
	settingsKey = "sharing"

	// RequestTTL is how long a request waits for an answer, RefusedTTL how
	// long who was refused cannot ask the same again.
	RequestTTL = 7 * 24 * time.Hour
	RefusedTTL = 24 * time.Hour

	maxRequestsFrom = 20
	maxRequestsTo   = 50
	maxGrants       = 500 // of one company
	numberDigits    = 9
)

var (
	ErrNoStorage = errors.New("permissions need the database (storage.path)")
	ErrNotFound  = errors.New("no such request or permission")
	ErrRefused   = errors.New("the request was refused a short while ago")
	ErrTooMany   = errors.New("too many requests or permissions")
)

// Settings is the control plane's settings table (*store.DB).
type Settings interface {
	GetSetting(key string) (string, bool, error)
	SetSetting(key, value string) error
}

// Ref names an account or a computer: "user:<id>" or "node:<id>".
type Ref string

const (
	userRef = "user:"
	nodeRef = "node:"
)

// User and Node make a Ref.
func User(id string) Ref { return Ref(userRef + id) }
func Node(id string) Ref { return Ref(nodeRef + id) }

// User returns the account a Ref names, false for a computer.
func (r Ref) User() (string, bool) { return strings.CutPrefix(string(r), userRef) }

// Node returns the computer a Ref names, false for an account.
func (r Ref) Node() (string, bool) { return strings.CutPrefix(string(r), nodeRef) }

// Grant lets an account, or everybody who may use a computer, connect to
// computers of a company.
type Grant struct {
	ID      string `json:"id"`
	Company string `json:"company"`
	// Computer is the only one it is for; empty means all of the company's,
	// also those added later.
	Computer  string     `json:"computer,omitempty"`
	To        Ref        `json:"to"`
	ExpiresAt *time.Time `json:"expires_at,omitempty"`
	CreatedBy string     `json:"created_by"`
	CreatedAt time.Time  `json:"created_at"`
}

// Covers reports whether the grant is for this computer of this company.
func (g Grant) Covers(company, nodeID string) bool {
	return g.Company == company && (g.Computer == "" || g.Computer == nodeID)
}

func (g Grant) expired(now time.Time) bool { return g.ExpiresAt != nil && !now.Before(*g.ExpiresAt) }

// Request asks whoever manages To for a Grant.
type Request struct {
	ID        string     `json:"id"`
	To        Ref        `json:"to"`
	From      string     `json:"from"` // the account that asks
	CreatedAt time.Time  `json:"created_at"`
	RefusedAt *time.Time `json:"refused_at,omitempty"`
}

func (r Request) expired(now time.Time) bool {
	if r.RefusedAt != nil {
		return now.Sub(*r.RefusedAt) >= RefusedTTL
	}
	return now.Sub(r.CreatedAt) >= RequestTTL
}

type state struct {
	Numbers  map[Ref]string `json:"numbers"`
	Grants   []Grant        `json:"grants"`
	Requests []Request      `json:"requests"`
}

func (s state) clone() state {
	numbers := maps.Clone(s.Numbers)
	if numbers == nil {
		numbers = map[Ref]string{}
	}
	return state{numbers, slices.Clone(s.Grants), slices.Clone(s.Requests)}
}

// Store keeps the state of one server.
type Store struct {
	mu       sync.RWMutex
	settings Settings // nil: nobody can share anything
	state    state
	byNumber map[string]Ref
	now      func() time.Time
}

// New returns a Store in which nothing can be shared.
func New() *Store { return &Store{now: time.Now, byNumber: map[string]Ref{}} }

// Load reads what was saved.
func Load(settings Settings) (*Store, error) {
	s := New()
	raw, ok, err := settings.GetSetting(settingsKey)
	if err != nil {
		return nil, err
	}
	if ok {
		if err := json.Unmarshal([]byte(raw), &s.state); err != nil {
			return nil, fmt.Errorf("the %s setting: %w", settingsKey, err)
		}
	}
	s.settings = settings
	s.index()
	return s, nil
}

func (s *Store) index() {
	s.byNumber = make(map[string]Ref, len(s.state.Numbers))
	for ref, n := range s.state.Numbers {
		s.byNumber[n] = ref
	}
}

// Available reports whether anything can be shared.
func (s *Store) Available() bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings != nil
}

// change edits a copy and keeps it once it is saved.
func (s *Store) change(edit func(*state) error) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.settings == nil {
		return ErrNoStorage
	}
	next := s.state.clone()
	if err := edit(&next); err != nil {
		return err
	}
	raw, err := json.Marshal(next)
	if err != nil {
		return err
	}
	if err := s.settings.SetSetting(settingsKey, string(raw)); err != nil {
		return err
	}
	s.state = next
	s.index()
	return nil
}

// Numbers returns the numbers of accounts and computers. Those without one get
// one.
func (s *Store) Numbers(refs ...Ref) (map[Ref]string, error) {
	out := make(map[Ref]string, len(refs))
	s.mu.RLock()
	for _, r := range refs {
		if n, ok := s.state.Numbers[r]; ok {
			out[r] = n
		}
	}
	s.mu.RUnlock()
	if len(out) == len(refs) {
		return out, nil
	}
	err := s.change(func(st *state) error {
		used := make(map[string]bool, len(st.Numbers))
		for _, n := range st.Numbers {
			used[n] = true
		}
		for _, r := range refs {
			for st.Numbers[r] == "" {
				n, err := newNumber()
				if err != nil {
					return err
				}
				if !used[n] {
					used[n], st.Numbers[r] = true, n
				}
			}
			out[r] = st.Numbers[r]
		}
		return nil
	})
	return out, err
}

// newNumber returns nine random digits, the first of which is not 0.
func newNumber() (string, error) {
	n, err := rand.Int(rand.Reader, big.NewInt(900_000_000))
	if err != nil {
		return "", err
	}
	return fmt.Sprint(n.Int64() + 100_000_000), nil
}

// Find returns who or what has a number, however it is spaced.
func (s *Store) Find(number string) (Ref, bool) {
	digits := strings.Map(func(r rune) rune {
		if r == ' ' || r == '-' || r == '.' || r == '\u00a0' {
			return -1
		}
		return r
	}, number)
	if len(digits) != numberDigits {
		return "", false
	}
	s.mu.RLock()
	defer s.mu.RUnlock()
	ref, ok := s.byNumber[digits]
	return ref, ok
}

// Grants lists the permissions that have not run out.
func (s *Store) Grants() []Grant {
	s.mu.RLock()
	defer s.mu.RUnlock()
	now, out := s.now(), []Grant{}
	for _, g := range s.state.Grants {
		if !g.expired(now) {
			out = append(out, g)
		}
	}
	return out
}

// Requests lists the requests that wait for an answer or were just refused.
func (s *Store) Requests() []Request {
	s.mu.RLock()
	defer s.mu.RUnlock()
	now, out := s.now(), []Request{}
	for _, r := range s.state.Requests {
		if !r.expired(now) {
			out = append(out, r)
		}
	}
	return out
}

// Request returns one that still waits for an answer.
func (s *Store) Request(id string) (Request, bool) {
	for _, r := range s.Requests() {
		if r.ID == id && r.RefusedAt == nil {
			return r, true
		}
	}
	return Request{}, false
}

func newID(prefix string) (string, error) {
	b := make([]byte, 8)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	return prefix + hex.EncodeToString(b), nil
}

// Ask records a request. Asking again while one waits returns that one, and
// added is false.
func (s *Store) Ask(from string, to Ref) (r Request, added bool, err error) {
	id, err := newID("r_")
	if err != nil {
		return Request{}, false, err
	}
	waiting := errors.New("already asked")
	err = s.change(func(st *state) error {
		now, sent, received := s.now(), 0, 0
		st.Requests = slices.DeleteFunc(st.Requests, func(r Request) bool { return r.expired(now) })
		for _, old := range st.Requests {
			switch {
			case old.From == from && old.To == to && old.RefusedAt != nil:
				return ErrRefused
			case old.From == from && old.To == to:
				r = old
				return waiting
			}
			if old.From == from {
				sent++
			}
			if old.To == to {
				received++
			}
		}
		if sent >= maxRequestsFrom || received >= maxRequestsTo {
			return ErrTooMany
		}
		r = Request{ID: id, To: to, From: from, CreatedAt: now.UTC()}
		st.Requests = append(st.Requests, r)
		return nil
	})
	if err == waiting {
		return r, false, nil
	}
	return r, err == nil, err
}

// Refuse turns a request down. It stays for RefusedTTL, for the asker to see.
func (s *Store) Refuse(id string) error {
	return s.change(func(st *state) error {
		for i, r := range st.Requests {
			if now := s.now().UTC(); r.ID == id && r.RefusedAt == nil && !r.expired(now) {
				st.Requests[i].RefusedAt = &now
				return nil
			}
		}
		return ErrNotFound
	})
}

// Withdraw deletes a request.
func (s *Store) Withdraw(id string) error {
	return s.change(func(st *state) error {
		n := len(st.Requests)
		if st.Requests = slices.DeleteFunc(st.Requests, func(r Request) bool { return r.ID == id }); len(st.Requests) == n {
			return ErrNotFound
		}
		return nil
	})
}

// Give adds permissions, each in place of an older one for the same. request
// is the one they answer, empty for none; if it is gone nothing is given.
func (s *Store) Give(request string, grants []Grant) ([]Grant, error) {
	grants = slices.Clone(grants)
	for i := range grants {
		id, err := newID("g_")
		if err != nil {
			return nil, err
		}
		grants[i].ID, grants[i].CreatedAt = id, s.now().UTC()
	}
	err := s.change(func(st *state) error {
		now := s.now()
		if request != "" {
			n := len(st.Requests)
			st.Requests = slices.DeleteFunc(st.Requests, func(r Request) bool {
				return r.ID == request && r.RefusedAt == nil && !r.expired(now)
			})
			if len(st.Requests) == n {
				return ErrNotFound
			}
		}
		for _, g := range grants {
			st.Grants = slices.DeleteFunc(st.Grants, func(old Grant) bool {
				return old.Company == g.Company && old.Computer == g.Computer && old.To == g.To
			})
			n := 0
			for _, old := range st.Grants {
				if old.Company == g.Company {
					n++
				}
			}
			if n >= maxGrants {
				return ErrTooMany
			}
			st.Grants = append(st.Grants, g)
		}
		return nil
	})
	return grants, err
}

// Revoke deletes a permission.
func (s *Store) Revoke(id string) error {
	return s.change(func(st *state) error {
		n := len(st.Grants)
		if st.Grants = slices.DeleteFunc(st.Grants, func(g Grant) bool { return g.ID == id }); len(st.Grants) == n {
			return ErrNotFound
		}
		return nil
	})
}

// Expire deletes the permissions that have run out, and returns them.
func (s *Store) Expire() ([]Grant, error) {
	now := s.now()
	over := func(g Grant) bool { return g.expired(now) }
	s.mu.RLock()
	some := slices.ContainsFunc(s.state.Grants, over)
	s.mu.RUnlock()
	if !some {
		return nil, nil
	}
	var gone []Grant
	err := s.change(func(st *state) error {
		gone = drop(&st.Grants, over)
		return nil
	})
	return gone, err
}

func drop(from *[]Grant, which func(Grant) bool) (dropped []Grant) {
	*from = slices.DeleteFunc(*from, func(g Grant) bool {
		if !which(g) {
			return false
		}
		dropped = append(dropped, g)
		return true
	})
	return dropped
}

// Forget deletes the permissions and requests of an account or a computer that
// is gone, or of a computer that has changed hands. keepNumber is for the
// latter.
func (s *Store) Forget(ref Ref, keepNumber bool) error {
	return s.forget(func(st *state) {
		if !keepNumber {
			delete(st.Numbers, ref)
		}
		user, isUser := ref.User()
		node, isNode := ref.Node()
		drop(&st.Grants, func(g Grant) bool { return g.To == ref || isNode && g.Computer == node })
		st.Requests = slices.DeleteFunc(st.Requests, func(r Request) bool {
			return r.To == ref || isUser && r.From == user
		})
	})
}

// ForgetCompany deletes the permissions a deleted company gave.
func (s *Store) ForgetCompany(id string) error {
	return s.forget(func(st *state) {
		drop(&st.Grants, func(g Grant) bool { return g.Company == id })
	})
}

// forget is a change that need not be saved when it changes nothing.
func (s *Store) forget(edit func(*state)) error {
	nothing := errors.New("nothing to forget")
	err := s.change(func(st *state) error {
		n, g, r := len(st.Numbers), len(st.Grants), len(st.Requests)
		edit(st)
		if len(st.Numbers) == n && len(st.Grants) == g && len(st.Requests) == r {
			return nothing
		}
		return nil
	})
	if err == nothing || errors.Is(err, ErrNoStorage) {
		return nil
	}
	return err
}
