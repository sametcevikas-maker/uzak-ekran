package auth

// Digits sent to an email show that it is somebody's own.

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/hex"
	"fmt"
	"math/big"
	"sync"
	"time"
)

const (
	codeTTL = 15 * time.Minute
	// codeMinutes is codeTTL in the mails.
	codeMinutes = "15"

	codeTries  = 5
	maxPending = 1000

	signUpDigits = 6
	// resetDigits: anybody may have codes sent for an account, and guess them, day
	// after day. The right one takes the account over.
	resetDigits = 8
)

// pending is what waits for a mailed code: a sign-up, or a new password.
type pending struct {
	// user is the account to make, or the one that forgot its password. Nil when
	// there is nothing to do with the email, which only its owner may learn: no
	// code fits then.
	user *User
	// company and kind are of a sign-up.
	company string
	kind    string

	code    string
	tries   int
	expires time.Time
}

type waiting struct {
	mu   sync.Mutex
	byID map[string]*pending
}

func newWaiting() *waiting { return &waiting{byID: map[string]*pending{}} }

// keep stores p under a random ID. Not under its email: whoever types
// the code would otherwise confirm the password somebody else had chosen.
func (w *waiting) keep(p *pending) (string, error) {
	id := make([]byte, 16)
	if _, err := rand.Read(id); err != nil {
		return "", err
	}
	w.mu.Lock()
	defer w.mu.Unlock()
	now := time.Now()
	for id, p := range w.byID {
		if now.After(p.expires) {
			delete(w.byID, id)
		}
	}
	if len(w.byID) >= maxPending {
		return "", ErrTooMany
	}
	p.expires = now.Add(codeTTL)
	key := hex.EncodeToString(id)
	w.byID[key] = p
	return key, nil
}

func (w *waiting) drop(id string) {
	w.mu.Lock()
	defer w.mu.Unlock()
	delete(w.byID, id)
}

// take hands out what waits for a code, once. known is false when there is
// none (any more).
func (w *waiting) take(id, code string) (p *pending, known bool) {
	w.mu.Lock()
	defer w.mu.Unlock()
	p, ok := w.byID[id]
	if !ok || time.Now().After(p.expires) {
		delete(w.byID, id)
		return nil, false
	}
	if subtle.ConstantTimeCompare([]byte(code), []byte(p.code)) == 1 && p.user != nil {
		delete(w.byID, id)
		return p, true
	}
	if p.tries++; p.tries >= codeTries {
		delete(w.byID, id)
		return nil, false
	}
	return nil, true
}

func newCode(digits int) (string, error) {
	n, err := rand.Int(rand.Reader, new(big.Int).Exp(big.NewInt(10), big.NewInt(int64(digits)), nil))
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("%0*d", digits, n), nil
}
