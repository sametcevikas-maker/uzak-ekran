package key

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"errors"
	"strings"
	"testing"
)

func TestIsZero(t *testing.T) {
	var zp Private
	if !zp.IsZero() {
		t.Fatal("zero private key not reported as zero")
	}
	if (Private{1}).IsZero() {
		t.Fatal("non-zero private key reported as zero")
	}
	var zpub Public
	if !zpub.IsZero() {
		t.Fatal("zero public key not reported as zero")
	}
	if NewPrivate().Public().IsZero() {
		t.Fatal("real public key reported as zero")
	}
}

func TestNewPrivateIsClampedAndRandom(t *testing.T) {
	a, b := NewPrivate(), NewPrivate()
	if a == b {
		t.Fatal("two NewPrivate calls returned the same key")
	}
	for _, k := range []Private{a, b} {
		if k[0]&7 != 0 {
			t.Fatalf("low 3 bits of byte 0 not cleared: %08b", k[0])
		}
		if k[31]&128 != 0 || k[31]&64 == 0 {
			t.Fatalf("byte 31 not clamped: %08b", k[31])
		}
	}
}

func TestPublicTextAndJSON(t *testing.T) {
	pub := NewPrivate().Public()

	txt, err := pub.MarshalText()
	if err != nil {
		t.Fatal(err)
	}
	if string(txt) != pub.String() {
		t.Fatalf("MarshalText = %q, want %q", txt, pub.String())
	}
	var back Public
	if err := back.UnmarshalText(txt); err != nil || back != pub {
		t.Fatalf("UnmarshalText round trip: %v", err)
	}

	type wrap struct {
		Key Public `json:"key"`
	}
	js, err := json.Marshal(wrap{pub})
	if err != nil {
		t.Fatal(err)
	}
	if want := `{"key":"` + pub.String() + `"}`; string(js) != want {
		t.Fatalf("json = %s, want %s", js, want)
	}
	var w wrap
	if err := json.Unmarshal(js, &w); err != nil || w.Key != pub {
		t.Fatalf("json round trip: %v", err)
	}

	before := Public{7}
	bad := before
	if err := bad.UnmarshalText([]byte("bozuk!")); !errors.Is(err, ErrInvalidKey) {
		t.Fatalf("UnmarshalText bad input: err = %v, want ErrInvalidKey", err)
	}
	if bad != before {
		t.Fatal("UnmarshalText changed the key on error")
	}
	if err := json.Unmarshal([]byte(`{"key":"abc"}`), &w); err == nil {
		t.Fatal("json accepted a short key")
	}
}

func TestHexForms(t *testing.T) {
	k := NewPrivate()
	for _, h := range []string{k.Hex(), k.Public().Hex()} {
		if len(h) != 2*Len || h != strings.ToLower(h) {
			t.Fatalf("hex form %q: want %d lower-case chars", h, 2*Len)
		}
	}
	pub := k.Public()
	if got, err := ParsePublicHex(strings.ToUpper(pub.Hex())); err != nil || got != pub {
		t.Fatalf("upper-case hex: %v", err)
	}
	for _, s := range []string{"", "zz", pub.Hex()[:62], pub.Hex() + "00", "g" + pub.Hex()[1:]} {
		if _, err := ParsePublicHex(s); !errors.Is(err, ErrInvalidKey) {
			t.Fatalf("ParsePublicHex(%q): err = %v, want ErrInvalidKey", s, err)
		}
	}
}

func TestParseErrors(t *testing.T) {
	b31 := base64.StdEncoding.EncodeToString(make([]byte, Len-1))
	b33 := base64.StdEncoding.EncodeToString(make([]byte, Len+1))
	valid := NewPrivate().String()
	for _, s := range []string{"", "abc", b31, b33, "!" + valid[1:], " " + valid,
		base64.RawStdEncoding.EncodeToString(make([]byte, Len))} {
		if _, err := ParsePrivate(s); !errors.Is(err, ErrInvalidKey) {
			t.Fatalf("ParsePrivate(%q): err = %v, want ErrInvalidKey", s, err)
		}
		if _, err := ParsePublic(s); !errors.Is(err, ErrInvalidKey) {
			t.Fatalf("ParsePublic(%q): err = %v, want ErrInvalidKey", s, err)
		}
	}
}

func TestShortString(t *testing.T) {
	pub := NewPrivate().Public()
	got := pub.ShortString()
	if want := "[" + pub.String()[:5] + "]"; got != want {
		t.Fatalf("ShortString = %q, want %q", got, want)
	}
	if strings.Contains(got, pub.String()) {
		t.Fatal("ShortString leaks the whole key")
	}
}

func TestSharedSealOpen(t *testing.T) {
	a, b := NewPrivate(), NewPrivate()
	ab, err := a.Shared(b.Public())
	if err != nil {
		t.Fatal(err)
	}
	ba, err := b.Shared(a.Public())
	if err != nil {
		t.Fatal(err)
	}
	for _, msg := range [][]byte{{}, []byte("x"), bytes.Repeat([]byte{0xAB}, 64*1024)} {
		s1, s2 := ab.Seal(msg), ab.Seal(msg)
		if bytes.Equal(s1, s2) {
			t.Fatal("two seals of the same message are identical (nonce reused)")
		}
		got, ok := ba.Open(s1)
		if !ok || !bytes.Equal(got, msg) {
			t.Fatalf("open of %d-byte message failed", len(msg))
		}
	}
	sealed := ab.Seal([]byte("merhaba"))
	for n := 0; n < 24+16; n++ {
		if _, ok := ba.Open(sealed[:n]); ok {
			t.Fatalf("opened a %d-byte truncated box", n)
		}
	}
	tampered := append([]byte(nil), sealed...)
	tampered[0] ^= 1 // nonce
	if _, ok := ba.Open(tampered); ok {
		t.Fatal("opened a box with a changed nonce")
	}
	c := NewPrivate()
	ac, _ := a.Shared(c.Public())
	if _, ok := ac.Open(sealed); ok {
		t.Fatal("opened with the wrong shared key")
	}
}

func TestSharedRefusesLowOrder(t *testing.T) {
	if _, err := NewPrivate().Shared(Public{}); !errors.Is(err, ErrLowOrder) {
		t.Fatalf("Shared(zero): err = %v, want ErrLowOrder", err)
	}
}
