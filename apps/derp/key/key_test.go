package key

import (
	"bytes"
	"testing"
)

func TestRoundTrip(t *testing.T) {
	k := NewPrivate()
	if k.IsZero() {
		t.Fatal("zero key")
	}
	p, err := ParsePrivate(k.String())
	if err != nil || p != k {
		t.Fatalf("private round trip: %v", err)
	}
	pub := k.Public()
	q, err := ParsePublic(pub.String())
	if err != nil || q != pub {
		t.Fatalf("public round trip: %v", err)
	}
	h, err := ParsePublicHex(pub.Hex())
	if err != nil || h != pub {
		t.Fatalf("hex round trip: %v", err)
	}
	if _, err := ParsePublic("abc"); err == nil {
		t.Fatal("short key accepted")
	}
}

// RFC 7748 section 6.1 test vector.
func TestPublicVector(t *testing.T) {
	priv := mustHex(t, "77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a")
	want := mustHex(t, "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a")
	var k Private
	copy(k[:], priv)
	got := k.Public()
	if !bytes.Equal(got[:], want) {
		t.Fatalf("public key = %x, want %x", got, want)
	}
}

func TestSealOpen(t *testing.T) {
	a, b := NewPrivate(), NewPrivate()
	msg := []byte("merhaba")
	sealed, err := a.Seal(b.Public(), msg)
	if err != nil {
		t.Fatal(err)
	}
	got, ok := b.Open(a.Public(), sealed)
	if !ok || !bytes.Equal(got, msg) {
		t.Fatal("open failed")
	}
	c := NewPrivate()
	if _, ok := b.Open(c.Public(), sealed); ok {
		t.Fatal("opened with wrong sender key")
	}
	sealed[len(sealed)-1] ^= 1
	if _, ok := b.Open(a.Public(), sealed); ok {
		t.Fatal("opened tampered box")
	}
}

func mustHex(t *testing.T, s string) []byte {
	t.Helper()
	k, err := ParsePublicHex(s)
	if err != nil {
		t.Fatal(err)
	}
	return k[:]
}

// Low-order points must be refused, not panic (a malicious server or peer
// could otherwise crash a node).
func TestLowOrderKeysAreRefused(t *testing.T) {
	a := NewPrivate()
	for _, lo := range []Public{{}, {1}} {
		if _, err := a.Seal(lo, []byte("x")); err == nil {
			t.Fatalf("Seal accepted low-order key %x", lo)
		}
		if _, ok := a.Open(lo, make([]byte, 64)); ok {
			t.Fatalf("Open accepted low-order key %x", lo)
		}
	}
}
