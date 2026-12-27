package sharing

import (
	"errors"
	"regexp"
	"testing"
	"time"
)

type memory struct {
	value string
	set   bool
	fail  bool
	saves int
}

func (m *memory) GetSetting(string) (string, bool, error) { return m.value, m.set, nil }
func (m *memory) SetSetting(_, value string) error {
	if m.fail {
		return errors.New("disk full")
	}
	m.value, m.set = value, true
	m.saves++
	return nil
}

func open(t *testing.T, m *memory) *Store {
	t.Helper()
	s, err := Load(m)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestNumbers(t *testing.T) {
	m := &memory{}
	s := open(t, m)
	got, err := s.Numbers(User("a"), Node("a"), Node("b"))
	if err != nil {
		t.Fatal(err)
	}
	seen := map[string]bool{}
	for ref, n := range got {
		if seen[n] || !regexp.MustCompile(`^[1-9]\d{8}$`).MatchString(n) {
			t.Errorf("%s has the number %q", ref, n)
		}
		seen[n] = true
		for _, typed := range []string{n, n[:3] + " " + n[3:6] + " " + n[6:], " " + n[:3] + "-" + n[3:]} {
			if found, ok := s.Find(typed); !ok || found != ref {
				t.Errorf("Find(%q) = %q, %v", typed, found, ok)
			}
		}
	}
	saves := m.saves
	again, _ := open(t, m).Numbers(User("a"), Node("a"))
	if again[User("a")] != got[User("a")] || again[Node("a")] != got[Node("a")] || m.saves != saves {
		t.Error("numbers change, or are saved for nothing")
	}
	if err := s.Forget(Node("a"), false); err != nil {
		t.Fatal(err)
	}
	if _, ok := s.Find(got[Node("a")]); ok {
		t.Error("the number of a deleted computer still leads somewhere")
	}
	for _, bad := range []string{"", "12345678", "1234567890", "abcdefghi"} {
		if _, ok := s.Find(bad); ok {
			t.Errorf("Find(%q)", bad)
		}
	}
}

func TestRequests(t *testing.T) {
	s := open(t, &memory{})
	now := time.Now()
	s.now = func() time.Time { return now }
	r, added, err := s.Ask("a", Node("x"))
	if err != nil || !added {
		t.Fatal(added, err)
	}
	if again, added, err := s.Ask("a", Node("x")); err != nil || added || again.ID != r.ID {
		t.Error("asked twice")
	}
	if err := s.Refuse(r.ID); err != nil {
		t.Fatal(err)
	}
	if _, ok := s.Request(r.ID); ok || !errors.Is(s.Refuse(r.ID), ErrNotFound) {
		t.Error("a refused request still waits")
	}
	if _, err := s.Give(r.ID, []Grant{{Company: "c", To: User("a")}}); !errors.Is(err, ErrNotFound) || len(s.Grants()) != 0 {
		t.Error("a refused request was accepted")
	}
	if _, _, err := s.Ask("a", Node("x")); !errors.Is(err, ErrRefused) {
		t.Errorf("asked again at once: %v", err)
	}
	now = now.Add(RefusedTTL)
	if _, added, err := s.Ask("a", Node("x")); err != nil || !added {
		t.Errorf("a day later: %v %v", added, err)
	}
	now = now.Add(RequestTTL)
	if len(s.Requests()) != 0 {
		t.Error("an old request still waits")
	}
	for i := 0; i < maxRequestsFrom; i++ {
		if _, _, err := s.Ask("b", Node(string(rune('a'+i)))); err != nil {
			t.Fatal(err)
		}
	}
	if _, _, err := s.Ask("b", Node("one more")); !errors.Is(err, ErrTooMany) {
		t.Errorf("one more: %v", err)
	}
}

func TestGrants(t *testing.T) {
	m := &memory{}
	s := open(t, m)
	soon := time.Now().Add(time.Hour)
	if _, err := s.Give("", []Grant{{Company: "c", Computer: "x", To: User("a"), ExpiresAt: &soon}}); err != nil {
		t.Fatal(err)
	}
	if _, err := s.Give("", []Grant{{Company: "c", Computer: "x", To: User("a")}, {Company: "c", To: Node("n")}}); err != nil {
		t.Fatal(err)
	}
	s = open(t, m)
	if got := s.Grants(); len(got) != 2 || got[0].ExpiresAt != nil || got[0].ID == got[1].ID {
		t.Errorf("a new permission takes the old one's place: %+v", got)
	}
	m.fail = true
	if err := s.Revoke(s.Grants()[0].ID); err == nil || len(s.Grants()) != 2 {
		t.Error("changed without being saved")
	}
	m.fail = false
	if err := s.Forget(Node("n"), true); err != nil || len(s.Grants()) != 1 {
		t.Errorf("Forget: %v, %v", err, s.Grants())
	}
	saves := m.saves
	if err := s.Forget(Node("n"), true); err != nil || m.saves != saves {
		t.Error("saved although nothing changed")
	}
	if err := s.ForgetCompany("c"); err != nil || len(s.Grants()) != 0 {
		t.Errorf("ForgetCompany: %v, %v", err, s.Grants())
	}
}

func TestDamagedSetting(t *testing.T) {
	if _, err := Load(&memory{value: "{", set: true}); err == nil {
		t.Error("loaded")
	}
	if s := New(); s.Available() || s.Forget(User("a"), false) != nil {
		t.Error("New can share nothing and forget everything")
	}
}
