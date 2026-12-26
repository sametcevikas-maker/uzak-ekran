package stun

import (
	"encoding/binary"
	"errors"
	"net/netip"
	"testing"
)

func TestRequestLayout(t *testing.T) {
	tx := NewTxID()
	req := Request(tx)
	if len(req) != 48 {
		t.Fatalf("request is %d bytes, want 48 (padded against amplification)", len(req))
	}
	if n := int(binary.BigEndian.Uint16(req[2:4])); n != len(req)-headerLen || n%4 != 0 {
		t.Fatalf("message length %d, want %d and a multiple of 4", n, len(req)-headerLen)
	}
	resp6 := Response(tx, netip.MustParseAddrPort("[2001:db8::1]:1"))
	if len(resp6) >= len(req) {
		t.Fatalf("IPv6 response (%d bytes) is not shorter than the request (%d)", len(resp6), len(req))
	}
	if NewTxID() == NewTxID() {
		t.Fatal("two random transaction IDs are equal")
	}
}

func TestRoundTripAddresses(t *testing.T) {
	for _, s := range []string{
		"0.0.0.0:0", "255.255.255.255:65535", "192.0.2.1:3478",
		"[::]:1", "[fd7a:115c:a1e0::1]:41641", "[2001:db8::ffff]:65535",
	} {
		addr := netip.MustParseAddrPort(s)
		tx := NewTxID()
		gotTx, got, err := ParseResponse(Response(tx, addr))
		if err != nil || gotTx != tx || got != addr {
			t.Fatalf("%s: got %v %v %v", s, gotTx, got, err)
		}
	}
	// IPv4-mapped IPv6 addresses are sent as plain IPv4.
	mapped := netip.MustParseAddrPort("[::ffff:192.0.2.1]:80")
	_, got, err := ParseResponse(Response(NewTxID(), mapped))
	if err != nil || got != netip.MustParseAddrPort("192.0.2.1:80") {
		t.Fatalf("mapped address: got %v %v", got, err)
	}
}

func TestIs(t *testing.T) {
	req := Request(NewTxID())
	if !Is(req) {
		t.Fatal("request not recognised")
	}
	if Is(req[:headerLen-1]) {
		t.Fatal("19-byte packet recognised")
	}
	for _, mut := range []func(b []byte){
		func(b []byte) { b[0] |= 0x80 },
		func(b []byte) { b[0] |= 0x40 },
		func(b []byte) { b[4] ^= 1 },
		func(b []byte) { b[7] ^= 1 },
	} {
		b := append([]byte(nil), req...)
		mut(b)
		if Is(b) {
			t.Fatalf("mutated packet %x recognised", b[:8])
		}
	}
}

func TestParseRequestRejects(t *testing.T) {
	tx := NewTxID()
	good := Request(tx)
	cases := map[string][]byte{
		"empty":     nil,
		"header-1":  good[:headerLen-1],
		"truncated": good[:len(good)-1],
		"response":  Response(tx, netip.MustParseAddrPort("192.0.2.1:1")),
	}
	badCookie := append([]byte(nil), good...)
	badCookie[5] ^= 0xFF
	cases["bad cookie"] = badCookie
	longLen := append([]byte(nil), good...)
	binary.BigEndian.PutUint16(longLen[2:4], 0xFFFF)
	cases["length past end"] = longLen
	for name, b := range cases {
		if _, err := ParseRequest(b); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
	// A header that announces attributes it does not carry is refused...
	if _, err := ParseRequest(good[:headerLen]); !errors.Is(err, ErrMalformed) {
		t.Errorf("header announcing %d missing bytes: err = %v", len(good)-headerLen, err)
	}
	// ...but a bare header with length 0 is a valid request.
	bare := append([]byte(nil), good[:headerLen]...)
	binary.BigEndian.PutUint16(bare[2:4], 0)
	if got, err := ParseRequest(bare); err != nil || got != tx {
		t.Errorf("bare header with length 0: %v", err)
	}
}

func TestParseResponseRejects(t *testing.T) {
	tx := NewTxID()
	good := Response(tx, netip.MustParseAddrPort("192.0.2.1:3478"))
	set := func(i int, v byte) []byte {
		b := append([]byte(nil), good...)
		b[i] = v
		return b
	}
	cases := map[string][]byte{
		"empty":         nil,
		"header only":   good[:headerLen],
		"truncated":     good[:len(good)-1],
		"request":       Request(tx),
		"bad family":    set(headerLen+5, 0x03),
		"attr len past": set(headerLen+3, 0xFF),
		"unknown attr":  set(headerLen+1, 0x99),
		"short attr":    set(headerLen+3, 0x02),
	}
	for name, b := range cases {
		if _, _, err := ParseResponse(b); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestParseResponseFallsBackToMappedAddress(t *testing.T) {
	tx := NewTxID()
	b := Response(tx, netip.MustParseAddrPort("192.0.2.1:3478"))
	// Turn XOR-MAPPED-ADDRESS into a plain MAPPED-ADDRESS holding 198.51.100.9:7.
	binary.BigEndian.PutUint16(b[headerLen:], attrMappedAddress)
	binary.BigEndian.PutUint16(b[headerLen+6:], 7)
	copy(b[headerLen+8:], []byte{198, 51, 100, 9})
	_, got, err := ParseResponse(b)
	if err != nil || got != netip.MustParseAddrPort("198.51.100.9:7") {
		t.Fatalf("got %v %v", got, err)
	}
}

func fuzzSeeds(f *testing.F) {
	tx := TxID{1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12}
	f.Add(Request(tx))
	f.Add(Response(tx, netip.MustParseAddrPort("192.0.2.1:3478")))
	f.Add(Response(tx, netip.MustParseAddrPort("[2001:db8::1]:41641")))
	f.Add([]byte{})
	f.Add(make([]byte, headerLen))
	long := Request(tx)
	binary.BigEndian.PutUint16(long[2:4], 0xFFFF)
	f.Add(long)
}

func FuzzParseRequest(f *testing.F) {
	fuzzSeeds(f)
	f.Fuzz(func(t *testing.T, b []byte) {
		tx, err := ParseRequest(b)
		if err != nil {
			if !errors.Is(err, ErrMalformed) {
				t.Fatalf("unexpected error type: %v", err)
			}
			return
		}
		if !Is(b) {
			t.Fatal("accepted a packet that Is rejects")
		}
		if got, _ := ParseRequest(Request(tx)); got != tx {
			t.Fatal("transaction ID does not round trip")
		}
	})
}

func FuzzParseResponse(f *testing.F) {
	fuzzSeeds(f)
	f.Fuzz(func(t *testing.T, b []byte) {
		tx, addr, err := ParseResponse(b)
		if err != nil {
			if !errors.Is(err, ErrMalformed) {
				t.Fatalf("unexpected error type: %v", err)
			}
			return
		}
		if !addr.IsValid() {
			t.Fatal("accepted response without a valid address")
		}
		tx2, addr2, err := ParseResponse(Response(tx, addr))
		if err != nil || tx2 != tx || addr2.Port() != addr.Port() || addr2.Addr() != addr.Addr().Unmap() {
			t.Fatalf("re-encoded response differs: %v %v %v", tx2, addr2, err)
		}
	})
}
