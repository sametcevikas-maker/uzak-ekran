package stun

import (
	"encoding/hex"
	"net/netip"
	"testing"
)

func TestRequestResponseRoundTrip(t *testing.T) {
	for _, s := range []string{"203.0.113.7:41641", "[2001:db8::1]:3478"} {
		addr := netip.MustParseAddrPort(s)
		tx := NewTxID()
		req := Request(tx)
		if !Is(req) {
			t.Fatal("request not recognised as STUN")
		}
		got, err := ParseRequest(req)
		if err != nil || got != tx {
			t.Fatalf("ParseRequest: %v", err)
		}
		resp := Response(tx, addr)
		tx2, mapped, err := ParseResponse(resp)
		if err != nil {
			t.Fatalf("ParseResponse: %v", err)
		}
		if tx2 != tx || mapped != addr {
			t.Fatalf("got %v %v, want %v %v", tx2, mapped, tx, addr)
		}
	}
}

// RFC 5769 section 2.2: sample IPv4 response.
func TestRFC5769IPv4Response(t *testing.T) {
	msg, _ := hex.DecodeString(
		"0101003c2112a442b7e7a701bc34d686fa87dfae" +
			"8022000b7465737420766563746f7220" +
			"002000080001a147e112a643" +
			"000800149ae1a1c3b7d1a7d77c5e0a9fbdb8c3a6c6d75b6d" +
			"80280004c07d4c96")
	tx, addr, err := ParseResponse(msg)
	if err != nil {
		t.Fatal(err)
	}
	if want := netip.MustParseAddrPort("192.0.2.1:32853"); addr != want {
		t.Fatalf("addr = %v, want %v", addr, want)
	}
	if hex.EncodeToString(tx[:]) != "b7e7a701bc34d686fa87dfae" {
		t.Fatalf("tx = %x", tx)
	}
}

func TestIsRejectsWireGuard(t *testing.T) {
	wg := make([]byte, 148)
	wg[0] = 1
	if Is(wg) {
		t.Fatal("WireGuard initiation detected as STUN")
	}
	if Is([]byte{0, 1}) {
		t.Fatal("short packet detected as STUN")
	}
}
