// Package links lets a browser read a file by its address alone, for a while:
// a picture, a player or a download in a page cannot send an access token.
package links

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"net/http"
	"strconv"
	"strings"
	"time"
)

// Age is how long a link works.
const Age = 6 * time.Hour

// Signer makes links and knows its own. They stop working when the program ends.
type Signer struct{ key []byte }

// New returns a Signer with a key of its own.
func New() (*Signer, error) {
	s := &Signer{key: make([]byte, 32)}
	_, err := rand.Read(s.key)
	return s, err
}

// Link returns one for an id, which must have no dot in it.
func (s *Signer) Link(id string, now time.Time) string {
	until := strconv.FormatInt(now.Add(Age).Unix(), 36)
	return id + "." + until + "." + s.sign(id, until)
}

func (s *Signer) sign(id, until string) string {
	mac := hmac.New(sha256.New, s.key)
	mac.Write([]byte(id + "." + until))
	return base64.RawURLEncoding.EncodeToString(mac.Sum(nil))
}

// ID returns what a link is for; false if it is not one, or too old.
func (s *Signer) ID(link string, now time.Time) (string, bool) {
	parts := strings.Split(link, ".")
	if len(parts) != 3 || !hmac.Equal([]byte(parts[2]), []byte(s.sign(parts[0], parts[1]))) {
		return "", false
	}
	until, err := strconv.ParseInt(parts[1], 36, 64)
	return parts[0], err == nil && now.Unix() <= until
}

// Slow gives a download as long as it needs while it moves: the server's own
// time limit is for ordinary answers.
func Slow(w http.ResponseWriter) http.ResponseWriter {
	return slow{w, http.NewResponseController(w)}
}

type slow struct {
	http.ResponseWriter
	conn *http.ResponseController
}

func (w slow) Write(p []byte) (int, error) {
	// A paused player stops reading. When this runs out it asks again from where it was.
	_ = w.conn.SetWriteDeadline(time.Now().Add(5 * time.Minute))
	return w.ResponseWriter.Write(p)
}
