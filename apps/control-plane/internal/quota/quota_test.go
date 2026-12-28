package quota

import (
	"errors"
	"testing"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
)

type settings map[string]string

func (s settings) GetSetting(key string) (string, bool, error) { v, ok := s[key]; return v, ok, nil }
func (s settings) SetSetting(key, value string) error          { s[key] = value; return nil }
func (s settings) SetSettings(values map[string]string) error {
	for k, v := range values {
		s[k] = v
	}
	return nil
}

// newQuota has "can", who signed up, "ece" in the same company, and "ali" in
// the main one. Each has stored as many bytes as stored says.
func newQuota(t *testing.T, stored map[string]int64) (*Quota, map[string]string) {
	t.Helper()
	saved := settings{}
	firms, err := companies.Load(saved)
	if err != nil {
		t.Fatal(err)
	}
	users, err := auth.NewUserStore(nil, "", "", zap.NewNop().Sugar())
	if err != nil {
		t.Fatal(err)
	}
	if _, err := users.Load(saved, zap.NewNop().Sugar()); err != nil {
		t.Fatal(err)
	}
	firm, err := firms.SignUp("Can", companies.KindPersonal, "can@x.com")
	if err != nil {
		t.Fatal(err)
	}
	ids := map[string]string{}
	for name, company := range map[string]string{"can": firm.ID, "ece": firm.ID, "ali": companies.Main} {
		u, err := users.Add(auth.NewAccount{Email: name + "@x.com", Password: "some-password", Company: company})
		if err != nil {
			t.Fatal(err)
		}
		ids[name] = u.ID
	}
	return &Quota{
		Limits: Limits{Computers: 2, Accounts: 3, Storage: 100}, Companies: firms, Users: users,
		Stored: []func(string, []string) (int64, error){func(_ string, of []string) (n int64, err error) {
			for _, id := range of {
				for name := range ids {
					if ids[name] == id {
						n += stored[name]
					}
				}
			}
			return n, nil
		}},
	}, ids
}

func TestOnlyThoseWhoSignedUpAreLimited(t *testing.T) {
	q, ids := newQuota(t, map[string]int64{"ali": 1000})
	can, _ := q.Users.Get(ids["can"])
	for _, c := range []struct {
		company string
		has     int
		more    bool
	}{{can.Company, 1, true}, {can.Company, 2, false}, {can.Company, 5, false}, {companies.Main, 50, true}} {
		if got := q.MoreComputers(c.company, c.has); got != c.more {
			t.Errorf("%s with %d computers: %v", c.company, c.has, got)
		}
	}
	if !q.MoreAccounts(can.Company, 2) || q.MoreAccounts(can.Company, 3) || !q.MoreAccounts(companies.Main, 3) {
		t.Error("accounts")
	}
	if _, err := q.Hold(ids["ali"], 1<<40); err != nil || q.Full(ids["ali"]) {
		t.Errorf("the main company: %v", err)
	}
}

func TestStorageIsCountedPerCompany(t *testing.T) {
	stored := map[string]int64{"can": 40, "ece": 30, "ali": 1000}
	q, ids := newQuota(t, stored)
	done, err := q.Hold(ids["can"], 30)
	if err != nil {
		t.Fatalf("exactly full: %v", err)
	}
	// What is on its way counts, also that of the others.
	if _, err := q.Hold(ids["ece"], 1); !errors.Is(err, ErrFull) || !q.Full(ids["ece"]) {
		t.Errorf("while the last file is saved: %v", err)
	}
	done()
	done() // once is enough
	if q.Full(ids["ece"]) {
		t.Error("full after the file was given up")
	}
	stored["can"] = 71
	if _, err := q.Hold(ids["ece"], 0); !errors.Is(err, ErrFull) {
		t.Errorf("over the limit: %v", err)
	}
}
