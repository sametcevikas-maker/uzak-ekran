package disco

import (
	"net/netip"
	"testing"

	"uzek.local/derp/key"
)

func TestRoundTrip(t *testing.T) {
	a, b := key.NewPrivate(), key.NewPrivate()
	msgs := []Message{
		&Ping{TxID: NewTxID(), NodeKey: key.NewPrivate().Public()},
		&Pong{TxID: NewTxID(), Src: netip.MustParseAddrPort("203.0.113.9:41641")},
		&Pong{TxID: NewTxID(), Src: netip.MustParseAddrPort("[2001:db8::7]:5")},
		&CallMeMaybe{Endpoints: []netip.AddrPort{
			netip.MustParseAddrPort("192.168.1.10:41641"),
			netip.MustParseAddrPort("[fd00::1]:41641"),
		}},
		&CallMeMaybe{},
	}
	for _, m := range msgs {
		pkt := Seal(a, b.Public(), m)
		if !Is(pkt) {
			t.Fatal("sealed packet not recognised")
		}
		sk, ok := SenderKey(pkt)
		if !ok || sk != a.Public() {
			t.Fatal("wrong sender key")
		}
		got, err := Open(b, a.Public(), pkt)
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
	pkt := Seal(mallory, b.Public(), &Ping{TxID: NewTxID()})
	// Mallory claims to be a.
	pub := a.Public()
	copy(pkt[len(Magic):], pub[:])
	if _, err := Open(b, a.Public(), pkt); err == nil {
		t.Fatal("forged ping accepted")
	}
	// Wrong recipient.
	pkt = Seal(a, mallory.Public(), &Ping{TxID: NewTxID()})
	if _, err := Open(b, a.Public(), pkt); err == nil {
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
