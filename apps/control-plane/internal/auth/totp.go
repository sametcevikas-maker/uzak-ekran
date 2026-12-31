package auth

// The codes of authenticator apps (RFC 6238) and the ones kept on paper.

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base32"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"net/url"
	"strings"
	"time"
)

const (
	// What every authenticator app takes for granted: SHA-1, six digits, a new
	// code every 30 seconds.
	totpPeriod = 30
	totpDigits = 6
	// totpSkew is how many codes before and after the current one are taken: the
	// clocks of the phone and the server are not the same.
	totpSkew = 1

	recoveryCodes = 10
	// recoveryLength is in base32 characters: 50 random bits.
	recoveryLength = 10
)

var base32Plain = base32.StdEncoding.WithPadding(base32.NoPadding)

// newSecret returns 160 random bits, as RFC 4226 recommends, the way the apps
// take them.
func newSecret() (string, error) {
	b := make([]byte, 20)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	return base32Plain.EncodeToString(b), nil
}

// totpCode is the code of a time step.
func totpCode(key []byte, step int64) string {
	mac := hmac.New(sha1.New, key)
	_ = binary.Write(mac, binary.BigEndian, step)
	sum := mac.Sum(nil)
	at := sum[len(sum)-1] & 0xf
	return fmt.Sprintf("%0*d", totpDigits, (binary.BigEndian.Uint32(sum[at:])&0x7fffffff)%1_000_000)
}

// totpStep returns the time step that code belongs to, if it is one of now and
// comes after the step last.
func totpStep(secret, code string, last int64, now time.Time) (int64, bool) {
	key, err := base32Plain.DecodeString(secret)
	if err != nil || len(key) == 0 {
		return 0, false
	}
	current := now.Unix() / totpPeriod
	for step := max(current-totpSkew, last+1); step <= current+totpSkew; step++ {
		if subtle.ConstantTimeCompare([]byte(code), []byte(totpCode(key, step))) == 1 {
			return step, true
		}
	}
	return 0, false
}

// totpURI is what the QR code says.
func totpURI(email, secret string) string {
	issuer := url.PathEscape("Uzak Ekran")
	return "otpauth://totp/" + issuer + ":" + url.PathEscape(email) + "?secret=" + secret + "&issuer=" + issuer
}

// newRecoveryCodes returns codes to keep on paper, and their hashes.
func newRecoveryCodes() (codes, hashes []string, err error) {
	for range recoveryCodes {
		b := make([]byte, recoveryLength)
		if _, err := rand.Read(b); err != nil {
			return nil, nil, err
		}
		code := base32Plain.EncodeToString(b)[:recoveryLength]
		codes = append(codes, strings.ToLower(code[:recoveryLength/2]+"-"+code[recoveryLength/2:]))
		hashes = append(hashes, recoveryHash(code))
	}
	return codes, hashes, nil
}

// recoveryHash is fast on purpose: the codes are random, so that nobody guesses
// one from its hash.
func recoveryHash(code string) string {
	sum := sha256.Sum256([]byte(code))
	return hex.EncodeToString(sum[:])
}

// cleanCode returns a code without what people type around it. The alphabet of
// the recovery codes has no 0, 1 and 8, which look like letters it has.
func cleanCode(code string) string {
	code = strings.ToUpper(strings.NewReplacer(" ", "", "-", "", "\t", "").Replace(strings.TrimSpace(code)))
	if len(code) == recoveryLength {
		code = strings.NewReplacer("0", "O", "1", "I", "8", "B").Replace(code)
	}
	return code
}
