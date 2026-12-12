// Package disco implements the path discovery messages that mesh nodes
// exchange to find a direct UDP path to each other (NAT hole punching).
//
// A disco packet travels either directly over UDP (on the same socket as
// WireGuard) or through a DERP relay:
//
//	magic(6) | sender disco public key(32) | nonce(24) | box(type(1) | version(1) | body)
//
// The box is NaCl box from the sender's disco private key to the receiver's
// disco public key, so only peers whose disco keys the control plane handed
// out can take part, and nobody on the path can forge or read a message.
//
// Messages:
//   - Ping: txid(12) | sender node key(32). Sent to every candidate address
//     of a peer; a Pong back proves the path works in both directions.
//   - Pong: txid(12) | ip(16) | port(2), the address the Ping came from
//     (what the pinger looks like from here).
//   - CallMeMaybe: n × (ip(16) | port(2)), the sender's own candidate
//     addresses, sent through DERP so that both sides start pinging at the
//     same time and open their NAT mappings.
package disco

import (
	"bytes"
	"crypto/rand"
	"encoding/binary"
	"errors"
	"net/netip"

	"uzek.local/derp/key"
)

// Magic starts every disco packet. Its first byte (0x55) differs from
// WireGuard message types (1-4) and STUN (top two bits zero).
const Magic = "UZDSC\x01"

const (
	headerLen = len(Magic) + key.Len
	version   = 0
	txIDLen   = 12
	addrLen   = 18

	typePing        byte = 0x01
	typePong        byte = 0x02
	typeCallMeMaybe byte = 0x03
)

// MaxCallMeMaybeEndpoints bounds the number of addresses in one CallMeMaybe.
const MaxCallMeMaybeEndpoints = 32

// TxID identifies a Ping and its Pong.
type TxID [txIDLen]byte

// NewTxID returns a random transaction ID.
func NewTxID() TxID {
	var t TxID
	if _, err := rand.Read(t[:]); err != nil {
		panic("disco: crypto/rand failed: " + err.Error())
	}
	return t
}

// Message is one of *Ping, *Pong, *CallMeMaybe.
type Message interface{ appendBody([]byte) []byte }

// Ping asks the receiver to answer with a Pong carrying the same TxID.
type Ping struct {
	TxID    TxID
	NodeKey key.Public
}

// Pong answers a Ping.
type Pong struct {
	TxID TxID
	Src  netip.AddrPort
}

// CallMeMaybe lists the sender's candidate addresses.
type CallMeMaybe struct {
	Endpoints []netip.AddrPort
}

func (m *Ping) appendBody(b []byte) []byte {
	b = append(b, typePing, version)
	b = append(b, m.TxID[:]...)
	return append(b, m.NodeKey[:]...)
}

func (m *Pong) appendBody(b []byte) []byte {
	b = append(b, typePong, version)
	b = append(b, m.TxID[:]...)
	return appendAddr(b, m.Src)
}

func (m *CallMeMaybe) appendBody(b []byte) []byte {
	b = append(b, typeCallMeMaybe, version)
	eps := m.Endpoints
	if len(eps) > MaxCallMeMaybeEndpoints {
		eps = eps[:MaxCallMeMaybeEndpoints]
	}
	for _, ep := range eps {
		b = appendAddr(b, ep)
	}
	return b
}

func appendAddr(b []byte, ap netip.AddrPort) []byte {
	ip16 := ap.Addr().As16()
	b = append(b, ip16[:]...)
	return binary.BigEndian.AppendUint16(b, ap.Port())
}

func readAddr(b []byte) netip.AddrPort {
	var ip16 [16]byte
	copy(ip16[:], b[:16])
	return netip.AddrPortFrom(netip.AddrFrom16(ip16).Unmap(), binary.BigEndian.Uint16(b[16:18]))
}

// Is reports whether pkt is a disco packet.
func Is(pkt []byte) bool {
	return len(pkt) >= headerLen && string(pkt[:len(Magic)]) == Magic
}

// SenderKey returns the sender's disco public key from a disco packet.
func SenderKey(pkt []byte) (key.Public, bool) {
	var k key.Public
	if !Is(pkt) {
		return k, false
	}
	copy(k[:], pkt[len(Magic):headerLen])
	return k, true
}

// Seal encodes m from priv to peer.
func Seal(priv key.Private, peer key.Public, m Message) []byte {
	pub := priv.Public()
	b := make([]byte, 0, headerLen+128)
	b = append(b, Magic...)
	b = append(b, pub[:]...)
	return append(b, priv.Seal(peer, m.appendBody(nil))...)
}

// ErrMalformed is returned for packets that fail to open or parse.
var ErrMalformed = errors.New("disco: malformed or unauthenticated message")

// Open authenticates and decodes a disco packet sent by sender to priv.
func Open(priv key.Private, sender key.Public, pkt []byte) (Message, error) {
	k, ok := SenderKey(pkt)
	if !ok || k != sender {
		return nil, ErrMalformed
	}
	body, ok := priv.Open(sender, pkt[headerLen:])
	if !ok || len(body) < 2 {
		return nil, ErrMalformed
	}
	typ, b := body[0], body[2:] // body[1] is the version; newer versions only append
	switch typ {
	case typePing:
		if len(b) < txIDLen+key.Len {
			return nil, ErrMalformed
		}
		m := &Ping{}
		copy(m.TxID[:], b[:txIDLen])
		copy(m.NodeKey[:], b[txIDLen:txIDLen+key.Len])
		return m, nil
	case typePong:
		if len(b) < txIDLen+addrLen {
			return nil, ErrMalformed
		}
		m := &Pong{Src: readAddr(b[txIDLen:])}
		copy(m.TxID[:], b[:txIDLen])
		return m, nil
	case typeCallMeMaybe:
		if len(b)%addrLen != 0 || len(b)/addrLen > MaxCallMeMaybeEndpoints {
			return nil, ErrMalformed
		}
		m := &CallMeMaybe{}
		for ; len(b) > 0; b = b[addrLen:] {
			m.Endpoints = append(m.Endpoints, readAddr(b))
		}
		return m, nil
	}
	return nil, ErrMalformed
}

// Equal reports whether two messages encode the same content (for tests).
func Equal(a, b Message) bool {
	return bytes.Equal(a.appendBody(nil), b.appendBody(nil))
}
