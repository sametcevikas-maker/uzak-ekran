package auth

import (
	"strings"
	"testing"
	"time"
)

// The SHA-1 rows of RFC 6238, appendix B, with six digits.
func TestTOTPVectors(t *testing.T) {
	key := []byte("12345678901234567890")
	secret := base32Plain.EncodeToString(key)
	for at, code := range map[int64]string{
		59: "287082", 1111111109: "081804", 1111111111: "050471", 1234567890: "005924", 2000000000: "279037", 20000000000: "353130",
	} {
		if got := totpCode(key, at/totpPeriod); got != code {
			t.Errorf("at %d: %s, want %s", at, got, code)
		}
		if step, ok := totpStep(secret, code, 0, time.Unix(at, 0)); !ok || step != at/totpPeriod {
			t.Errorf("at %d: %d %v", at, step, ok)
		}
	}
}

func TestTOTPWindow(t *testing.T) {
	secret, err := newSecret()
	if err != nil || len(secret) != 32 {
		t.Fatalf("%q %v", secret, err)
	}
	key, _ := base32Plain.DecodeString(secret)
	now := time.Unix(1_800_000_000, 0)
	step := now.Unix() / totpPeriod
	for d, want := range map[int64]bool{-2: false, -1: true, 0: true, 1: true, 2: false} {
		if _, ok := totpStep(secret, totpCode(key, step+d), 0, now); ok != want {
			t.Errorf("code of step %+d: %v", d, ok)
		}
	}
	// None works after itself or a later one.
	if _, ok := totpStep(secret, totpCode(key, step), step, now); ok {
		t.Error("a code worked twice")
	}
	if _, ok := totpStep(secret, totpCode(key, step-1), step, now); ok {
		t.Error("an older code worked after a newer one")
	}
	for _, bad := range []string{"", "12345", "1234567", "abcdef"} {
		if _, ok := totpStep(secret, bad, 0, now); ok {
			t.Errorf("%q worked", bad)
		}
	}
	if _, ok := totpStep("", totpCode(nil, step), 0, now); ok {
		t.Error("an empty secret has codes")
	}
}

func TestTOTPURI(t *testing.T) {
	if got, want := totpURI("a+b?c@x.com", "ABC"), "otpauth://totp/Uzak%20Ekran:a+b%3Fc@x.com?secret=ABC&issuer=Uzak%20Ekran"; got != want {
		t.Errorf("%s, want %s", got, want)
	}
}

func TestRecoveryCodes(t *testing.T) {
	codes, hashes, err := newRecoveryCodes()
	if err != nil || len(codes) != recoveryCodes || len(hashes) != recoveryCodes {
		t.Fatal(codes, hashes, err)
	}
	two := &twoFactor{Secret: "ABC", Recovery: hashes}
	// Typed from paper: capitals, spaces, and digits that look like letters.
	typed := strings.NewReplacer("o", "0", "i", "1", "b", "8", "-", " ").Replace(" " + codes[3] + " ")
	left := two.use(strings.ToUpper(typed), time.Now())
	if left == nil || len(left.Recovery) != recoveryCodes-1 || len(two.Recovery) != recoveryCodes {
		t.Fatalf("%q of %q: %+v", typed, codes[3], left)
	}
	if left.use(codes[3], time.Now()) != nil {
		t.Error("a recovery code worked twice")
	}
	if left.use(codes[4], time.Now()) == nil {
		t.Error("the others do not work any more")
	}
	if two.use("aaaaa-aaaaa", time.Now()) != nil {
		t.Error("any code works")
	}
}
