// Package stun implements the small part of STUN (RFC 5389) that mesh nodes
// need: Binding requests and their XOR-MAPPED-ADDRESS responses. A node sends
// a Binding request from its WireGuard UDP socket and learns the public
// ip:port its NAT mapped that socket to.
package stun

import (
	"crypto/rand"
	"encoding/binary"
	"errors"
	"net/netip"
)

const (
	headerLen   = 20
	magicCookie = 0x2112A442

	typeBindingRequest = 0x0001
	typeBindingSuccess = 0x0101

	attrMappedAddress    = 0x0001
	attrXorMappedAddress = 0x0020
	attrSoftware         = 0x8022

	familyIPv4 = 0x01
	familyIPv6 = 0x02
)

// TxID is a STUN transaction ID.
type TxID [12]byte

// ErrMalformed is returned for packets that are not valid STUN messages.
var ErrMalformed = errors.New("stun: malformed message")

// NewTxID returns a random transaction ID.
func NewTxID() TxID {
	var t TxID
	if _, err := rand.Read(t[:]); err != nil {
		panic("stun: crypto/rand failed: " + err.Error())
	}
	return t
}

// Is reports whether b looks like a STUN message (first two bits zero and the
// magic cookie in place). It is used to tell STUN apart from WireGuard and
// disco packets arriving on the same UDP socket.
func Is(b []byte) bool {
	return len(b) >= headerLen && b[0]&0xC0 == 0 &&
		binary.BigEndian.Uint32(b[4:8]) == magicCookie
}

// Request returns a Binding request with the given transaction ID. It is
// padded (SOFTWARE attribute) to 48 bytes, longer than any response, so
// that servers can refuse short requests and never amplify traffic.
func Request(tx TxID) []byte {
	const software = "uzakmesh stun client 1.0"
	attrLen := 4 + len(software) + pad(len(software))
	b := make([]byte, headerLen+attrLen)
	binary.BigEndian.PutUint16(b[0:2], typeBindingRequest)
	binary.BigEndian.PutUint16(b[2:4], uint16(attrLen))
	binary.BigEndian.PutUint32(b[4:8], magicCookie)
	copy(b[8:20], tx[:])
	binary.BigEndian.PutUint16(b[20:22], attrSoftware)
	binary.BigEndian.PutUint16(b[22:24], uint16(len(software)))
	copy(b[24:], software)
	return b
}

// ParseRequest returns the transaction ID of a Binding request.
func ParseRequest(b []byte) (TxID, error) {
	if !Is(b) || binary.BigEndian.Uint16(b[0:2]) != typeBindingRequest {
		return TxID{}, ErrMalformed
	}
	if int(binary.BigEndian.Uint16(b[2:4]))+headerLen > len(b) {
		return TxID{}, ErrMalformed
	}
	var tx TxID
	copy(tx[:], b[8:20])
	return tx, nil
}

// Response returns a Binding success response telling the requester that it
// was seen at addr.
func Response(tx TxID, addr netip.AddrPort) []byte {
	ip := addr.Addr().Unmap()
	ipLen := 4
	family := byte(familyIPv4)
	if ip.Is6() {
		ipLen = 16
		family = familyIPv6
	}
	attrLen := 4 + 4 + ipLen
	b := make([]byte, headerLen+attrLen)
	binary.BigEndian.PutUint16(b[0:2], typeBindingSuccess)
	binary.BigEndian.PutUint16(b[2:4], uint16(attrLen))
	binary.BigEndian.PutUint32(b[4:8], magicCookie)
	copy(b[8:20], tx[:])

	a := b[headerLen:]
	binary.BigEndian.PutUint16(a[0:2], attrXorMappedAddress)
	binary.BigEndian.PutUint16(a[2:4], uint16(4+ipLen))
	a[4] = 0
	a[5] = family
	binary.BigEndian.PutUint16(a[6:8], addr.Port()^uint16(magicCookie>>16))
	xorKey := xorKey(tx)
	raw := ip.AsSlice()
	for i := range raw {
		a[8+i] = raw[i] ^ xorKey[i]
	}
	return b
}

// ParseResponse returns the transaction ID and mapped address of a Binding
// success response.
func ParseResponse(b []byte) (TxID, netip.AddrPort, error) {
	if !Is(b) || binary.BigEndian.Uint16(b[0:2]) != typeBindingSuccess {
		return TxID{}, netip.AddrPort{}, ErrMalformed
	}
	msgLen := int(binary.BigEndian.Uint16(b[2:4]))
	if headerLen+msgLen > len(b) {
		return TxID{}, netip.AddrPort{}, ErrMalformed
	}
	var tx TxID
	copy(tx[:], b[8:20])

	var mapped, xorMapped netip.AddrPort
	attrs := b[headerLen : headerLen+msgLen]
	for len(attrs) >= 4 {
		typ := binary.BigEndian.Uint16(attrs[0:2])
		l := int(binary.BigEndian.Uint16(attrs[2:4]))
		if 4+l > len(attrs) {
			return TxID{}, netip.AddrPort{}, ErrMalformed
		}
		val := attrs[4 : 4+l]
		switch typ {
		case attrXorMappedAddress:
			if ap, ok := parseAddr(val, true, tx); ok {
				xorMapped = ap
			}
		case attrMappedAddress:
			if ap, ok := parseAddr(val, false, tx); ok {
				mapped = ap
			}
		}
		adv := 4 + l + pad(l)
		if adv > len(attrs) {
			break
		}
		attrs = attrs[adv:]
	}
	switch {
	case xorMapped.IsValid():
		return tx, xorMapped, nil
	case mapped.IsValid():
		return tx, mapped, nil
	}
	return TxID{}, netip.AddrPort{}, ErrMalformed
}

func parseAddr(val []byte, xor bool, tx TxID) (netip.AddrPort, bool) {
	if len(val) < 4 {
		return netip.AddrPort{}, false
	}
	family := val[1]
	port := binary.BigEndian.Uint16(val[2:4])
	var ipLen int
	switch family {
	case familyIPv4:
		ipLen = 4
	case familyIPv6:
		ipLen = 16
	default:
		return netip.AddrPort{}, false
	}
	if len(val) < 4+ipLen {
		return netip.AddrPort{}, false
	}
	raw := make([]byte, ipLen)
	copy(raw, val[4:4+ipLen])
	if xor {
		port ^= uint16(magicCookie >> 16)
		k := xorKey(tx)
		for i := range raw {
			raw[i] ^= k[i]
		}
	}
	ip, ok := netip.AddrFromSlice(raw)
	if !ok {
		return netip.AddrPort{}, false
	}
	return netip.AddrPortFrom(ip, port), true
}

func xorKey(tx TxID) [16]byte {
	var k [16]byte
	binary.BigEndian.PutUint32(k[0:4], magicCookie)
	copy(k[4:], tx[:])
	return k
}

func pad(n int) int { return (4 - n%4) % 4 }
