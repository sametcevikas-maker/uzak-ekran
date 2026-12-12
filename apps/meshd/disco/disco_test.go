package disco

import (
	"net/netip"
	"testing"
	"time"

	"uzek.local/derp/key"
)

func shared(t *testing.T, a key.Private, b key.Public) *key.Shared {
	t.Helper()
	s, err := a.Shared(b)
	if err != nil {
		t.Fatal(err)
	}
	return &s
}

func TestRoundTrip(t *testing.T) {
	a, b := key.NewPrivate(), key.NewPrivate()
	ab, ba := shared(t, a, b.Public()), shared(t, b, a.Public())
	msgs := []Message{
		&Ping{TxID: NewTxID(), NodeKey: key.NewPrivate().Public(), Sent: time.UnixMilli(time.Now().UnixMilli())},
		&Pong{TxID: NewTxID(), Src: netip.MustParseAddrPort("203.0.113.9:41641")},
		&Pong{TxID: NewTxID(), Src: netip.MustParseAddrPort("[2001:db8::7]:5")},
		&CallMeMaybe{Endpoints: []netip.AddrPort{
			netip.MustParseAddrPort("192.168.1.10:41641"),
			netip.MustParseAddrPort("[fd00::1]:41641"),
		}},
		&CallMeMaybe{},
	}
	for _, m := range msgs {
		pkt := Seal(ab, a.Public(), m)
		if !Is(pkt) {
			t.Fatal("sealed packet not recognised")
		}
		sk, ok := SenderKey(pkt)
		if !ok || sk != a.Public() {
			t.Fatal("wrong sender key")
		}
		got, err := Open(ba, pkt)
		if err != nil {
			t.Fatalf("%T: %v", m, err)
		}
		if !Equal(got, m) {
			t.Fatalf("got %#v, want %#v", got, m)
		}
	}
}

func TestOpenRejectsForgery(t *testing.T) {
	a, b, mallory := key.NewPrivate(), key.NewPrivate(), key.NewPrivate()
	// Mallory seals with its own key but claims to be a.
	pkt := Seal(shared(t, mallory, b.Public()), a.Public(), &Ping{TxID: NewTxID()})
	if _, err := Open(shared(t, b, a.Public()), pkt); err == nil {
		t.Fatal("forged ping accepted")
	}
	// Sealed for someone else.
	pkt = Seal(shared(t, a, mallory.Public()), a.Public(), &Ping{TxID: NewTxID()})
	if _, err := Open(shared(t, b, a.Public()), pkt); err == nil {
		t.Fatal("ping for someone else accepted")
	}
}

func TestMagicDoesNotCollide(t *testing.T) {
	for typ := byte(1); typ <= 4; typ++ {
		wg := make([]byte, 148)
		wg[0] = typ
		if Is(wg) {
			t.Fatalf("WireGuard type %d detected as disco", typ)
		}
	}
}
