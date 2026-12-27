package node

import (
	"errors"
	"strings"
	"testing"
	"time"

	"uzek.local/control-plane/internal/companies"
)

func TestOneTimeKeyFormat(t *testing.T) {
	seen := map[string]bool{}
	for range 200 {
		key, err := newOneTimeKey()
		if err != nil {
			t.Fatal(err)
		}
		if len(key) != len("UZK-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX") || strings.Count(key, "-") != 5 {
			t.Fatalf("key %q", key)
		}
		if _, ok := hashOneTimeKey(key); !ok {
			t.Fatalf("own key %q not recognized", key)
		}
		if seen[key] {
			t.Fatalf("key %q twice", key)
		}
		seen[key] = true
	}
}

func TestOneTimeKeyIsForgivingToType(t *testing.T) {
	want, ok := hashOneTimeKey("UZK-01ABC-DEFGH-JKMNP-QRSTV-WXYZ0")
	if !ok {
		t.Fatal("valid key not recognized")
	}
	for _, typed := range []string{
		"uzk-01abc-defgh-jkmnp-qrstv-wxyz0",
		"UZK01ABCDEFGHJKMNPQRSTVWXYZ0",
		" uzk 01abc defgh jkmnp qrstv wxyz0 ",
		"UZK-OIABC-DEFGH-JKMNP-QRSTV-WXYZO",
		"UZK-0LABC-DEFGH-JKMNP-QRSTV-WXYZ0",
	} {
		if got, ok := hashOneTimeKey(typed); !ok || got != want {
			t.Errorf("%q not taken for the same key", typed)
		}
	}
	for _, other := range []string{
		"", "UZK", "s3cret-enrollment-key",
		"UZK-01ABC-DEFGH-JKMNP-QRSTV-WXYZ",   // short
		"UZK-01ABC-DEFGH-JKMNP-QRSTV-WXYZ00", // long
		"UZK-01ABC-DEFGH-JKMNP-QRSTV-WXYZU",  // U is not used
		"ABC-01ABC-DEFGH-JKMNP-QRSTV-WXYZ0",
	} {
		if _, ok := hashOneTimeKey(other); ok {
			t.Errorf("%q taken for a one-time key", other)
		}
	}
	if got, _ := hashOneTimeKey("UZK-01ABC-DEFGH-JKMNP-QRSTV-WXYZ1"); got == want {
		t.Error("different keys, same hash")
	}
}

func TestKeyStatus(t *testing.T) {
	past, k := testNow.Add(-time.Minute), EnrollmentKey{ExpiresAt: testNow.Add(time.Second)}
	if got := k.Status(testNow); got != KeyActive {
		t.Errorf("fresh key: %s", got)
	}
	if got := k.Status(k.ExpiresAt); got != KeyExpired {
		t.Errorf("at its expiry: %s", got)
	}
	k.RevokedAt = &past
	if got := k.Status(k.ExpiresAt); got != KeyRevoked {
		t.Errorf("revoked: %s", got)
	}
	k.RevokedAt, k.UsedAt = nil, &past
	if got := k.Status(k.ExpiresAt); got != KeyUsed {
		t.Errorf("used, then expired: %s", got)
	}
}

func TestOneTimeKeysNeedStorage(t *testing.T) {
	r, _ := newClockedRegistry()
	if _, _, err := r.CreateKey("x", "admin@x", companies.Main, 0); !errors.Is(err, ErrStorageRequired) {
		t.Fatalf("CreateKey without a store: %v", err)
	}
	if keys, err := r.Keys(); err != nil || len(keys) != 0 {
		t.Fatalf("Keys without a store: %v %v", keys, err)
	}
	if _, err := r.RevokeKey("x", "admin@x"); !errors.Is(err, ErrKeyNotFound) {
		t.Fatalf("RevokeKey without a store: %v", err)
	}
}
