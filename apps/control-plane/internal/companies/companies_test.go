package companies

import (
	"errors"
	"strings"
	"testing"
)

type memory struct {
	values map[string]string
	fail   bool
}

func (m *memory) GetSetting(key string) (string, bool, error) {
	v, ok := m.values[key]
	return v, ok, nil
}

func (m *memory) SetSetting(key, value string) error {
	if m.fail {
		return errors.New("disk full")
	}
	m.values[key] = value
	return nil
}

func load(t *testing.T, m *memory) *Store {
	t.Helper()
	s, err := Load(m)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestCompaniesAndTheirComputersAreKept(t *testing.T) {
	m := &memory{values: map[string]string{}}
	s := load(t, m)
	if list := s.List(); len(list) != 1 || list[0].ID != Main || list[0].Name == "" {
		t.Fatalf("a new server: %+v", list)
	}
	b, err := s.Add("  Beta   Ltd ", "admin@x")
	if err != nil || b.Name != "Beta Ltd" {
		t.Fatalf("add: %+v %v", b, err)
	}
	if _, err := s.Rename(Main, "Acme"); err != nil {
		t.Fatal(err)
	}
	for _, err := range []error{s.PlaceNode("pc-key", b.ID, nil), s.PlaceKey("k1", b.ID, nil)} {
		if err != nil {
			t.Fatal(err)
		}
	}

	s = load(t, m) // restart
	if list := s.List(); len(list) != 2 || list[0].Name != "Acme" || list[1].ID != b.ID {
		t.Fatalf("after a restart: %+v", list)
	}
	if s.OfNode("pc-key") != b.ID || s.OfKey("k1") != b.ID || s.OfNode("other") != Main || s.OfKey("other") != Main {
		t.Fatal("computers and keys are not where they were put")
	}
	if err := s.PlaceNode("pc-key", Main, nil); err != nil || s.OfNode("pc-key") != Main {
		t.Fatalf("back to the main company: %v", err)
	}
	// The next key forgets those that are no longer stored.
	if err := s.PlaceKey("k2", b.ID, nil); err != nil || s.OfKey("k1") != Main || s.OfKey("k2") != b.ID {
		t.Fatalf("keys: %v", err)
	}
}

func TestADeletedCompanysComputersDoNotJoinTheMainOne(t *testing.T) {
	s := load(t, &memory{values: map[string]string{}})
	b, _ := s.Add("Beta", "admin@x")
	if err := s.PlaceNode("pc-key", b.ID, nil); err != nil {
		t.Fatal(err)
	}
	if err := s.Remove(b.ID); err != nil {
		t.Fatal(err)
	}
	if got := s.OfNode("pc-key"); got != b.ID {
		t.Fatalf("the computer is in %q now", got)
	}
	if err := s.PlaceNode("pc-2", b.ID, nil); !errors.Is(err, ErrNotFound) {
		t.Fatalf("a computer for a deleted company: %v", err)
	}
	if err := s.Remove(Main); !errors.Is(err, ErrMain) {
		t.Fatalf("deleting the main company: %v", err)
	}
}

func TestCompanyNames(t *testing.T) {
	s := load(t, &memory{values: map[string]string{}})
	b, err := s.Add("Beta", "")
	if err != nil {
		t.Fatal(err)
	}
	for name, want := range map[string]error{" ": ErrBadName, strings.Repeat("ş", maxNameLength+1): ErrBadName, "BETA": ErrNameTaken} {
		if _, err := s.Add(name, ""); !errors.Is(err, want) {
			t.Errorf("%q: %v, want %v", name, err, want)
		}
	}
	if _, err := s.Rename(b.ID, "beta"); err != nil {
		t.Errorf("writing its own name differently: %v", err)
	}
	if _, err := s.Rename("nope", "x"); !errors.Is(err, ErrNotFound) {
		t.Errorf("renaming no company: %v", err)
	}
}

func TestAFailedChangeIsNotMade(t *testing.T) {
	m := &memory{values: map[string]string{}}
	s := load(t, m)
	b, _ := s.Add("Beta", "")
	saved := m.values[settingsKey]

	broken := errors.New("node not saved")
	if err := s.PlaceNode("pc-key", b.ID, func() error { return broken }); !errors.Is(err, broken) {
		t.Fatalf("PlaceNode: %v", err)
	}
	if s.OfNode("pc-key") != Main || m.values[settingsKey] != saved {
		t.Fatal("the computer changed company although it was not saved")
	}
	m.fail = true
	if _, err := s.Add("Gamma", ""); err == nil || len(s.List()) != 2 {
		t.Fatalf("add with a failing database: %v", err)
	}
	called := false
	if err := s.PlaceNode("pc-key", b.ID, func() error { called = true; return nil }); err == nil || called {
		t.Fatal("the computer was saved although its company was not")
	}
}

func TestStorage(t *testing.T) {
	if _, err := Load(&memory{values: map[string]string{settingsKey: "not json"}}); err == nil {
		t.Fatal("unreadable companies must stop the server")
	}
	s := New()
	if _, err := s.Add("Beta", ""); !errors.Is(err, ErrNoStorage) || s.CanStore() {
		t.Fatalf("add without storage: %v", err)
	}
	// Computers still enroll into the main company.
	if err := s.PlaceNode("pc-key", Main, func() error { return nil }); err != nil {
		t.Fatal(err)
	}
}
