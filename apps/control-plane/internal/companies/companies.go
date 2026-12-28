// Package companies keeps the companies that share this server and which
// computer belongs to which one (ADR-016).
//
// A computer is known here by its public key, not by its node ID: one that is
// deleted in the panel and let back in later returns to its own company. A
// computer or enrollment key without an entry belongs to Main, which is where
// everything was before there were companies.
package companies

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode/utf8"
)

const (
	// Main is the ID of the company that always exists: the one that runs the
	// server.
	Main = "main"
	// mainName is its name until someone renames it.
	mainName = "Ana firma"

	// settingsKey is the settings row that holds everything. Not a table: a
	// control plane from before companies must still open the database.
	settingsKey = "companies"

	maxCompanies = 5000
	// maxNameLength leaves room for a registered name ("... Sanayi ve Ticaret
	// Limited Şirketi").
	maxNameLength = 120

	// KindPersonal is the "company" of one person who signed up for themselves,
	// KindCompany that of anybody else.
	KindPersonal = "personal"
	KindCompany  = "company"
)

var (
	ErrNoStorage = errors.New("companies need persistent storage (storage.path)")
	ErrNotFound  = errors.New("company not found")
	ErrBadName   = fmt.Errorf("a company needs a name of at most %d characters", maxNameLength)
	ErrNameTaken = errors.New("a company with this name already exists")
	ErrTooMany   = errors.New("too many companies")
	ErrMain      = errors.New("the main company cannot be deleted")
	ErrInUse     = errors.New("the company still has accounts or computers")
	ErrBadKind   = errors.New("the kind is personal or company")
)

// Settings is where the companies are kept (internal/store).
type Settings interface {
	GetSetting(key string) (string, bool, error)
	SetSetting(key, value string) error
}

// Company is one customer of the server, or the one that runs it.
type Company struct {
	ID        string     `json:"id"`
	Name      string     `json:"name"`
	CreatedBy string     `json:"created_by,omitempty"`
	CreatedAt *time.Time `json:"created_at,omitempty"`
	// Kind is KindPersonal or KindCompany; empty means the latter.
	Kind string `json:"kind,omitempty"`
	// SignedUp: somebody made it by signing up (ADR-017), not who runs the
	// server. Its computers are nobody else's, not even the server admin's.
	SignedUp bool `json:"signed_up,omitempty"`
}

// state is what is saved. It is replaced as a whole, never changed in place.
type state struct {
	Companies []Company `json:"companies"`
	// Nodes maps a computer's public key to its company, Keys a one-time
	// enrollment key's ID. Entries outlive a deleted company on purpose: its
	// computers must not turn up in Main.
	Nodes map[string]string `json:"nodes"`
	Keys  map[string]string `json:"keys"`
	// Closed are the deleted companies of those who signed up: what is left of
	// them must not fall to who runs the server.
	Closed []string `json:"closed,omitempty"`
}

// Store holds the companies.
type Store struct {
	// Edit is held by whoever adds or deletes a company, or puts an account in
	// one, so that no account ends up in a company deleted meanwhile.
	Edit sync.Mutex

	mu       sync.RWMutex
	settings Settings // nil: only Main, nothing can be added
	state    state
}

// New returns a store with only the main company and no storage.
func New() *Store {
	return &Store{state: state{Companies: []Company{{ID: Main, Name: mainName}}}}
}

// Load reads the saved companies. On an error the caller must not go on: with
// an empty store every computer would belong to Main.
func Load(settings Settings) (*Store, error) {
	s := New()
	raw, found, err := settings.GetSetting(settingsKey)
	if err != nil {
		return nil, err
	}
	if found {
		var saved state
		if err := json.Unmarshal([]byte(raw), &saved); err != nil {
			return nil, fmt.Errorf("saved companies: %w", err)
		}
		if !slices.ContainsFunc(saved.Companies, func(c Company) bool { return c.ID == Main }) {
			saved.Companies = append(s.state.Companies, saved.Companies...)
		}
		s.state = saved
	}
	s.settings = settings
	return s, nil
}

// change saves what edit makes of a copy of the state and puts it in place.
// commit, when given, runs in between; if it fails nothing changes.
func (s *Store) change(edit func(*state) error, commit func() error) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := state{Companies: slices.Clone(s.state.Companies), Nodes: maps.Clone(s.state.Nodes), Keys: maps.Clone(s.state.Keys), Closed: slices.Clone(s.state.Closed)}
	if next.Nodes == nil {
		next.Nodes = map[string]string{}
	}
	if next.Keys == nil {
		next.Keys = map[string]string{}
	}
	if err := edit(&next); err != nil {
		return err
	}
	if s.settings == nil {
		return ErrNoStorage
	}
	if err := s.save(next); err != nil {
		return err
	}
	if commit != nil {
		if err := commit(); err != nil {
			return errors.Join(err, s.save(s.state))
		}
	}
	s.state = next
	return nil
}

func (s *Store) save(st state) error {
	raw, err := json.Marshal(st)
	if err != nil {
		return err
	}
	if err := s.settings.SetSetting(settingsKey, string(raw)); err != nil {
		return fmt.Errorf("saving companies: %w", err)
	}
	return nil
}

// SignedUp reports whether a company was made by somebody signing up, also
// when it is deleted by now.
func (s *Store) SignedUp(id string) bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	c, _ := s.state.get(id)
	return c.SignedUp || slices.Contains(s.state.Closed, id)
}

// CanStore reports whether companies can be added.
func (s *Store) CanStore() bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings != nil
}

// List returns the companies: Main first, then by name.
func (s *Store) List() []Company {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := slices.Clone(s.state.Companies)
	slices.SortFunc(out, func(a, b Company) int {
		if (a.ID == Main) != (b.ID == Main) {
			if a.ID == Main {
				return -1
			}
			return 1
		}
		return strings.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name))
	})
	return out
}

// Get returns a company.
func (s *Store) Get(id string) (Company, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.state.get(id)
}

func (st *state) get(id string) (Company, bool) {
	i := slices.IndexFunc(st.Companies, func(c Company) bool { return c.ID == id })
	if i < 0 {
		return Company{}, false
	}
	return st.Companies[i], true
}

// cleanName returns the name as it is saved.
func cleanName(name string) (string, error) {
	name = strings.Join(strings.Fields(name), " ")
	if name == "" || utf8.RuneCountInString(name) > maxNameLength {
		return "", ErrBadName
	}
	return name, nil
}

// CheckName reports whether a company could have this name.
func CheckName(name string) error {
	_, err := cleanName(name)
	return err
}

// checkName is cleanName for a name that has to be the only one. except is the company that may
// already have it.
func (st *state) checkName(name, except string) (string, error) {
	name, err := cleanName(name)
	if err != nil {
		return "", err
	}
	for _, c := range st.Companies {
		// Names of those who signed up may repeat, and take none away.
		if c.ID != except && !c.SignedUp && strings.EqualFold(c.Name, name) {
			return "", ErrNameTaken
		}
	}
	return name, nil
}

// Add creates a company.
func (s *Store) Add(name, by string) (Company, error) {
	return s.add(Company{Name: name, CreatedBy: by})
}

// SignUp creates the company of somebody who signed up. Its name may be one
// that exists: two people can have the same, and nobody learns from an error
// who else uses the server.
func (s *Store) SignUp(name, kind, by string) (Company, error) {
	if kind != KindPersonal && kind != KindCompany {
		return Company{}, ErrBadKind
	}
	return s.add(Company{Name: name, CreatedBy: by, Kind: kind, SignedUp: true})
}

func (s *Store) add(c Company) (Company, error) {
	id := make([]byte, 6)
	if _, err := rand.Read(id); err != nil {
		return Company{}, err
	}
	now := time.Now().UTC()
	c.ID, c.CreatedAt = "c_"+hex.EncodeToString(id), &now
	err := s.change(func(st *state) (err error) {
		if len(st.Companies) >= maxCompanies {
			return ErrTooMany
		}
		if c.SignedUp {
			c.Name, err = cleanName(c.Name)
		} else {
			c.Name, err = st.checkName(c.Name, "")
		}
		if err != nil {
			return err
		}
		st.Companies = append(st.Companies, c)
		return nil
	}, nil)
	return c, err
}

// Rename changes a company's name.
func (s *Store) Rename(id, name string) (Company, error) {
	var out Company
	err := s.change(func(st *state) (err error) {
		i := slices.IndexFunc(st.Companies, func(c Company) bool { return c.ID == id })
		if i < 0 {
			return ErrNotFound
		}
		if st.Companies[i].Name, err = st.checkName(name, id); err != nil {
			return err
		}
		out = st.Companies[i]
		return nil
	}, nil)
	return out, err
}

// Remove deletes a company. The caller holds Edit and has checked that no
// account and no computer is left in it.
func (s *Store) Remove(id string) error {
	if id == Main {
		return ErrMain
	}
	return s.change(func(st *state) error {
		i := slices.IndexFunc(st.Companies, func(c Company) bool { return c.ID == id })
		if i < 0 {
			return ErrNotFound
		}
		if st.Companies[i].SignedUp {
			st.Closed = append(st.Closed, id)
		}
		st.Companies = slices.Delete(st.Companies, i, i+1)
		return nil
	}, nil)
}

// OfNode returns the company of the computer with this public key. It may be
// one that was deleted.
func (s *Store) OfNode(publicKey string) string {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return orMain(s.state.Nodes[publicKey])
}

// PlaceNode puts a computer in a company. commit, which may be nil, saves the
// computer itself; if it fails the computer stays where it was.
func (s *Store) PlaceNode(publicKey, company string, commit func() error) error {
	if company == Main && s.OfNode(publicKey) == Main {
		if commit == nil {
			return nil
		}
		return commit() // nothing to save here, also without storage
	}
	return s.change(func(st *state) error { return st.place(st.Nodes, publicKey, company) }, commit)
}

// OfKey returns the company a one-time enrollment key belongs to.
func (s *Store) OfKey(keyID string) string {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return orMain(s.state.Keys[keyID])
}

// PlaceKey says which company the computer that uses a one-time key joins.
// Entries of keys that are not in known are dropped.
func (s *Store) PlaceKey(keyID, company string, known []string) error {
	return s.change(func(st *state) error {
		maps.DeleteFunc(st.Keys, func(id, _ string) bool { return !slices.Contains(known, id) })
		return st.place(st.Keys, keyID, company)
	}, nil)
}

func (st *state) place(in map[string]string, key, company string) error {
	if _, ok := st.get(company); !ok {
		return ErrNotFound
	}
	if company == Main {
		delete(in, key)
	} else {
		in[key] = company
	}
	return nil
}

func orMain(id string) string {
	if id == "" {
		return Main
	}
	return id
}
