package push

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/hkdf"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"errors"
	"sync"
	"time"

	"github.com/golang-jwt/jwt/v5"
)

const (
	saltSize = 16
	authSize = 16
	// recordSize is what a message says its size is at most (RFC 8188); it also
	// is what every push service takes.
	recordSize = 4096
	// padTo hides how long a notification is from the push service.
	padTo = 1024
)

var errTooLong = errors.New("the notification is too long")

// seal encrypts a notification for one browser (RFC 8291): the push service in
// between cannot read it. own is a key pair for this one message.
func seal(plain []byte, browser *ecdh.PublicKey, auth []byte, own *ecdh.PrivateKey, salt []byte) ([]byte, error) {
	secret, err := own.ECDH(browser)
	if err != nil {
		return nil, err
	}
	ownKey := own.PublicKey().Bytes()
	secret, err = hkdf.Key(sha256.New, secret, auth, "WebPush: info\x00"+string(browser.Bytes())+string(ownKey), 32)
	if err != nil {
		return nil, err
	}
	key, err := hkdf.Key(sha256.New, secret, salt, "Content-Encoding: aes128gcm\x00", 16)
	if err != nil {
		return nil, err
	}
	nonce, err := hkdf.Key(sha256.New, secret, salt, "Content-Encoding: nonce\x00", 12)
	if err != nil {
		return nil, err
	}
	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	aead, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}
	out := binary.BigEndian.AppendUint32(append([]byte{}, salt...), recordSize)
	out = append(append(out, byte(len(ownKey))), ownKey...)
	if len(out)+len(plain)+aead.Overhead() > recordSize {
		return nil, errTooLong
	}
	return aead.Seal(out, nonce, plain, nil), nil
}

// pad ends a message as RFC 8188 wants the last record to end, and fills it up.
func pad(message []byte) []byte {
	size := (len(message)/padTo + 1) * padTo
	out := make([]byte, size)
	copy(out, message)
	out[len(message)] = 2
	return out
}

// encrypt is seal with a new key and salt.
func encrypt(message []byte, d Device) ([]byte, error) {
	browser, err := ecdh.P256().NewPublicKey(d.Key)
	if err != nil {
		return nil, err
	}
	own, err := ecdh.P256().GenerateKey(rand.Reader)
	if err != nil {
		return nil, err
	}
	salt := make([]byte, saltSize)
	_, _ = rand.Read(salt) // does not fail; see crypto/rand
	return seal(pad(message), browser, d.Auth, own, salt)
}

const (
	signedFor = 12 * time.Hour
	// renewBefore is how long before it runs out a signature is made anew. Apple
	// wants the same one for at least an hour.
	renewBefore = time.Hour
)

// signer shows push services that messages come from the server that a browser
// subscribed to (VAPID, RFC 8292).
type signer struct {
	key     *ecdsa.PrivateKey
	public  string // base64url, as browsers want it
	contact string // an https address: whom a push service may ask about these messages

	mu     sync.Mutex
	signed map[string]signature // by push service
}

type signature struct {
	header string
	until  time.Time
}

func newSigner(key *ecdsa.PrivateKey, contact string) (*signer, error) {
	public, err := key.PublicKey.Bytes()
	if err != nil {
		return nil, err
	}
	return &signer{key: key, public: base64.RawURLEncoding.EncodeToString(public), contact: contact, signed: map[string]signature{}}, nil
}

// header is the Authorization header for a push service (https://host).
func (s *signer) header(service string, now time.Time) (string, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if known, ok := s.signed[service]; ok && now.Before(known.until.Add(-renewBefore)) {
		return known.header, nil
	}
	until := now.Add(signedFor)
	token, err := jwt.NewWithClaims(jwt.SigningMethodES256, jwt.MapClaims{"aud": service, "exp": until.Unix(), "sub": s.contact}).SignedString(s.key)
	if err != nil {
		return "", err
	}
	header := "vapid t=" + token + ", k=" + s.public
	s.signed[service] = signature{header: header, until: until}
	return header, nil
}
