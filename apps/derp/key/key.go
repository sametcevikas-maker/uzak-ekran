// Package key holds the Curve25519 key types shared by the DERP server, the
// DERP client and the mesh daemon (meshd).
//
// The same 32-byte X25519 keys are used for three purposes:
//   - node keys: the WireGuard static key of a mesh node; also its identity
//     on DERP servers,
//   - disco keys: a separate key per node for authenticated path discovery
//     (ping/pong) messages,
//   - DERP server keys: used to authenticate clients during the handshake.
//
// Text form is standard base64 (as in WireGuard configuration files).
package key

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"fmt"

	"golang.org/x/crypto/curve25519"
	"golang.org/x/crypto/nacl/box"
)

// Len is the length of a key in bytes.
const Len = 32

// Private is an X25519 private key.
type Private [Len]byte

// Public is an X25519 public key.
type Public [Len]byte

// ErrInvalidKey is returned when a key's text form cannot be parsed.
var ErrInvalidKey = errors.New("key: invalid key")

// NewPrivate returns a new random, clamped private key.
func NewPrivate() Private {
	var k Private
	if _, err := rand.Read(k[:]); err != nil {
		panic("key: crypto/rand failed: " + err.Error())
	}
	k.clamp()
	return k
}

func (k *Private) clamp() {
	k[0] &= 248
	k[31] = (k[31] & 127) | 64
}

// IsZero reports whether k is the zero key.
func (k Private) IsZero() bool {
	var z Private
	return subtle.ConstantTimeCompare(k[:], z[:]) == 1
}

// Public returns the public key for k.
func (k Private) Public() Public {
	var p Public
	pub, err := curve25519.X25519(k[:], curve25519.Basepoint)
	if err != nil {
		// Only fails for low-order points, which a base-point multiplication
		// cannot produce.
		panic("key: X25519 failed: " + err.Error())
	}
	copy(p[:], pub)
	return p
}

// String returns the base64 form of the private key.
func (k Private) String() string { return base64.StdEncoding.EncodeToString(k[:]) }

// Hex returns the lower-case hex form (WireGuard UAPI uses this).
func (k Private) Hex() string { return hex.EncodeToString(k[:]) }

// ParsePrivate parses a base64 private key.
func ParsePrivate(s string) (Private, error) {
	var k Private
	if err := decodeBase64(k[:], s); err != nil {
		return Private{}, err
	}
	return k, nil
}

// ErrLowOrder is returned for a peer key that is a low-order point, which
// would make the shared secret all zeros.
var ErrLowOrder = errors.New("key: low-order public key")

// Shared is a precomputed NaCl box key (X25519 + XSalsa20-Poly1305) between
// two parties. Precomputing once per peer avoids a scalar multiplication per
// message.
type Shared struct{ k [Len]byte }

// Shared returns the box key between k and peer. It fails for low-order
// peer keys instead of panicking.
func (k Private) Shared(peer Public) (Shared, error) {
	if _, err := curve25519.X25519(k[:], peer[:]); err != nil {
		return Shared{}, ErrLowOrder
	}
	var s Shared
	priv := [Len]byte(k)
	pub := [Len]byte(peer)
	box.Precompute(&s.k, &pub, &priv)
	return s, nil
}

// Seal encrypts msg with a random nonce. The result is the nonce (24 bytes)
// followed by the sealed box.
func (s *Shared) Seal(msg []byte) []byte {
	var nonce [24]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		panic("key: crypto/rand failed: " + err.Error())
	}
	return box.SealAfterPrecomputation(nonce[:], msg, &nonce, &s.k)
}

// Open reverses Seal.
func (s *Shared) Open(sealed []byte) ([]byte, bool) {
	if len(sealed) < 24+box.Overhead {
		return nil, false
	}
	var nonce [24]byte
	copy(nonce[:], sealed[:24])
	return box.OpenAfterPrecomputation(nil, sealed[24:], &nonce, &s.k)
}

// Seal encrypts msg for peer (see Shared.Seal).
func (k Private) Seal(peer Public, msg []byte) ([]byte, error) {
	s, err := k.Shared(peer)
	if err != nil {
		return nil, err
	}
	return s.Seal(msg), nil
}

// Open reverses Seal for a message sealed by peer to k.
func (k Private) Open(peer Public, sealed []byte) ([]byte, bool) {
	s, err := k.Shared(peer)
	if err != nil {
		return nil, false
	}
	return s.Open(sealed)
}

// IsZero reports whether p is the zero key.
func (p Public) IsZero() bool { return p == Public{} }

// String returns the base64 form of the public key.
func (p Public) String() string { return base64.StdEncoding.EncodeToString(p[:]) }

// Hex returns the lower-case hex form (WireGuard UAPI uses this).
func (p Public) Hex() string { return hex.EncodeToString(p[:]) }

// ShortString returns a short, log-friendly form of the key.
func (p Public) ShortString() string {
	s := p.String()
	return "[" + s[:5] + "]"
}

// MarshalText implements encoding.TextMarshaler (base64).
func (p Public) MarshalText() ([]byte, error) { return []byte(p.String()), nil }

// UnmarshalText implements encoding.TextUnmarshaler (base64).
func (p *Public) UnmarshalText(b []byte) error {
	k, err := ParsePublic(string(b))
	if err != nil {
		return err
	}
	*p = k
	return nil
}

// ParsePublic parses a base64 public key.
func ParsePublic(s string) (Public, error) {
	var k Public
	if err := decodeBase64(k[:], s); err != nil {
		return Public{}, err
	}
	return k, nil
}

// ParsePublicHex parses a hex public key.
func ParsePublicHex(s string) (Public, error) {
	var k Public
	b, err := hex.DecodeString(s)
	if err != nil || len(b) != Len {
		return Public{}, fmt.Errorf("%w: %q", ErrInvalidKey, s)
	}
	copy(k[:], b)
	return k, nil
}

func decodeBase64(dst []byte, s string) error {
	b, err := base64.StdEncoding.DecodeString(s)
	if err != nil || len(b) != Len {
		return fmt.Errorf("%w: want %d bytes of base64", ErrInvalidKey, Len)
	}
	copy(dst, b)
	return nil
}
