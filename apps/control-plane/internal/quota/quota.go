// Package quota limits what somebody who signed up on their own takes of the
// server (ADR-017). It counts per company, which is what they got when they
// signed up. The companies that the server's own admin made have no limits.
package quota

import (
	"errors"
	"sync"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
)

// ErrFull means that a company's files and recordings take all they may.
var ErrFull = errors.New("no room left for this company's files and recordings")

// Limits are for each company of somebody who signed up.
type Limits struct {
	Computers int
	Accounts  int
	// Storage is for files in the chat and recordings of meetings, in bytes.
	Storage int64
}

// Quota keeps companies within their limits.
type Quota struct {
	Limits    Limits
	Companies *companies.Store
	Users     *auth.UserStore
	// Stored return what a company's things take, in bytes. users are its
	// accounts.
	Stored []func(company string, users []string) (int64, error)

	mu sync.Mutex
	// coming is what is being saved right now, by company.
	coming map[string]int64
}

// Of returns the limits of a company, false when it has none.
func (q *Quota) Of(company string) (Limits, bool) {
	return q.Limits, q.Companies.SignedUp(company)
}

// MoreComputers reports whether a company that has some may add one.
func (q *Quota) MoreComputers(company string, has int) bool {
	l, limited := q.Of(company)
	return !limited || has < l.Computers
}

// MoreAccounts is MoreComputers for accounts.
func (q *Quota) MoreAccounts(company string, has int) bool {
	l, limited := q.Of(company)
	return !limited || has < l.Accounts
}

// Used returns what a company's files and recordings take, in bytes.
func (q *Quota) Used(company string) (int64, error) {
	var users []string
	for _, u := range q.Users.List() {
		if u.Company == company {
			users = append(users, u.ID)
		}
	}
	var used int64
	for _, stored := range q.Stored {
		n, err := stored(company, users)
		if err != nil {
			return 0, err
		}
		used += n
	}
	return used, nil
}

// Hold makes room for size more bytes of a user, or returns ErrFull. Call done
// once they are counted in Stored, or were not saved.
func (q *Quota) Hold(user string, size int64) (done func(), err error) {
	u, ok := q.Users.Get(user)
	if !ok {
		return func() {}, nil
	}
	limits, limited := q.Of(u.Company)
	if !limited {
		return func() {}, nil
	}
	q.mu.Lock()
	defer q.mu.Unlock()
	used, err := q.Used(u.Company)
	if err != nil {
		return nil, err
	}
	if used+q.coming[u.Company]+size > limits.Storage {
		return nil, ErrFull
	}
	if q.coming == nil {
		q.coming = map[string]int64{}
	}
	q.coming[u.Company] += size
	return sync.OnceFunc(func() {
		q.mu.Lock()
		defer q.mu.Unlock()
		if q.coming[u.Company] -= size; q.coming[u.Company] == 0 {
			delete(q.coming, u.Company)
		}
	}), nil
}

// Full reports whether a user may save nothing more.
func (q *Quota) Full(user string) bool {
	done, err := q.Hold(user, 1)
	if err != nil {
		return errors.Is(err, ErrFull)
	}
	done()
	return false
}
