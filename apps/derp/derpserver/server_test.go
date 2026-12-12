package derpserver

import (
	"bytes"
	"context"
	"errors"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"
	"time"

	"github.com/coder/websocket"

	"uzek.local/derp/derpclient"
	"uzek.local/derp/derpproto"
	"uzek.local/derp/key"
	"uzek.local/derp/stun"
)

func newTestServer(t *testing.T, cfg Config) (*Server, string) {
	t.Helper()
	s := NewServer(cfg)
	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, s)
	hs := httptest.NewServer(mux)
	t.Cleanup(hs.Close)
	return s, hs.URL + derpproto.Path
}

func dial(t *testing.T, url string, priv key.Private) *derpclient.Client {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	c, err := derpclient.Dial(ctx, url, priv, derpclient.Options{})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { c.Close() })
	return c
}

func recv(t *testing.T, c *derpclient.Client) any {
	t.Helper()
	type res struct {
		m   any
		err error
	}
	ch := make(chan res, 1)
	go func() {
		m, err := c.Recv()
		ch <- res{m, err}
	}()
	select {
	case r := <-ch:
		if r.err != nil {
			t.Fatal(r.err)
		}
		return r.m
	case <-time.After(5 * time.Second):
		t.Fatal("timed out waiting for a DERP message")
	}
	return nil
}

func waitClients(t *testing.T, s *Server, n int) {
	t.Helper()
	deadline := time.Now().Add(5 * time.Second)
	for s.ClientCount() != n {
		if time.Now().After(deadline) {
			t.Fatalf("client count = %d, want %d", s.ClientCount(), n)
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func TestRelayBetweenTwoNodes(t *testing.T) {
	s, url := newTestServer(t, Config{RegionID: 7, RegionCode: "ist"})
	a, b := key.NewPrivate(), key.NewPrivate()
	ca, cb := dial(t, url, a), dial(t, url, b)
	waitClients(t, s, 2)

	if ca.ServerPublicKey() != s.PublicKey() {
		t.Fatal("client saw a different server key")
	}
	if ca.ServerInfo().RegionID != 7 {
		t.Fatalf("region = %d", ca.ServerInfo().RegionID)
	}

	msg := []byte("wireguard-paketi")
	if err := ca.Send(b.Public(), msg); err != nil {
		t.Fatal(err)
	}
	got, ok := recv(t, cb).(*derpclient.ReceivedPacket)
	if !ok {
		t.Fatalf("got %T, want *ReceivedPacket", got)
	}
	if got.Source != a.Public() || !bytes.Equal(got.Data, msg) {
		t.Fatalf("got %v %q", got.Source, got.Data)
	}

	// Ping/Pong through the server.
	if err := cb.Ping(42); err != nil {
		t.Fatal(err)
	}
	if p, ok := recv(t, cb).(*derpclient.Pong); !ok || p.Data != 42 {
		t.Fatalf("got %#v, want Pong 42", p)
	}
}

func TestPeerGoneForUnknownDestination(t *testing.T) {
	_, url := newTestServer(t, Config{})
	a := key.NewPrivate()
	ca := dial(t, url, a)
	nobody := key.NewPrivate().Public()
	if err := ca.Send(nobody, []byte("x")); err != nil {
		t.Fatal(err)
	}
	pg, ok := recv(t, ca).(*derpclient.PeerGone)
	if !ok || pg.Key != nobody || pg.Reason != derpproto.PeerGoneNotHere {
		t.Fatalf("got %#v", pg)
	}
}

func TestNewerConnectionReplacesOlder(t *testing.T) {
	s, url := newTestServer(t, Config{})
	a, b := key.NewPrivate(), key.NewPrivate()
	old := dial(t, url, a)
	waitClients(t, s, 1)
	newer := dial(t, url, a)
	cb := dial(t, url, b)
	waitClients(t, s, 2)

	if _, err := old.Recv(); err == nil {
		t.Fatal("old connection still open")
	}
	if err := cb.Send(a.Public(), []byte("hi")); err != nil {
		t.Fatal(err)
	}
	if p, ok := recv(t, newer).(*derpclient.ReceivedPacket); !ok || string(p.Data) != "hi" {
		t.Fatalf("newer connection got %#v", p)
	}
}

// A client that claims a public key without holding its private key must
// be refused.
func TestHandshakeRejectsWrongKeyProof(t *testing.T) {
	s, url := newTestServer(t, Config{})
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	conn, _, err := websocket.Dial(ctx, url, &websocket.DialOptions{Subprotocols: []string{derpproto.Subprotocol}})
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close(websocket.StatusNormalClosure, "")
	_, hello, err := conn.Read(ctx)
	if err != nil {
		t.Fatal(err)
	}
	_, serverPub, challenge, err := derpproto.DecodeServerHello(hello)
	if err != nil {
		t.Fatal(err)
	}
	attacker := key.NewPrivate()
	victim := key.NewPrivate().Public()
	ch, _ := derpproto.EncodeClientHello(attacker, serverPub, challenge, derpproto.ClientInfo{Version: 1})
	copy(ch[1:1+key.Len], victim[:]) // claim the victim's key
	if err := conn.Write(ctx, websocket.MessageBinary, ch); err != nil {
		t.Fatal(err)
	}
	_, f, err := conn.Read(ctx)
	if err == nil && derpproto.FrameType(f[0]) != derpproto.FrameError {
		t.Fatalf("server accepted a forged key proof (frame %x)", f[0])
	}
	if s.ClientCount() != 0 {
		t.Fatal("forged client registered")
	}
}

func TestVerifyHookCanRefuse(t *testing.T) {
	allowed := key.NewPrivate()
	_, url := newTestServer(t, Config{Verify: func(_ context.Context, k key.Public, info derpproto.ClientInfo) error {
		if k != allowed.Public() || info.Token != "gizli" {
			return errors.New("unknown node")
		}
		return nil
	}})
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if _, err := derpclient.Dial(ctx, url, key.NewPrivate(), derpclient.Options{Token: "gizli"}); err == nil || !strings.Contains(err.Error(), "unknown node") {
		t.Fatalf("unknown node accepted: %v", err)
	}
	c, err := derpclient.Dial(ctx, url, allowed, derpclient.Options{Token: "gizli"})
	if err != nil {
		t.Fatal(err)
	}
	c.Close()
}

func TestPinnedServerKey(t *testing.T) {
	_, url := newTestServer(t, Config{})
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	_, err := derpclient.Dial(ctx, url, key.NewPrivate(), derpclient.Options{ServerKey: key.NewPrivate().Public()})
	if err == nil {
		t.Fatal("dial succeeded with the wrong pinned server key")
	}
}

func TestSTUN(t *testing.T) {
	s := NewServer(Config{})
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	go s.RunSTUN(ctx, pc)

	c, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	tx := stun.NewTxID()
	if _, err := c.WriteTo(stun.Request(tx), pc.LocalAddr()); err != nil {
		t.Fatal(err)
	}
	c.SetReadDeadline(time.Now().Add(5 * time.Second))
	buf := make([]byte, 1500)
	n, err := c.Read(buf)
	if err != nil {
		t.Fatal(err)
	}
	gotTx, addr, err := stun.ParseResponse(buf[:n])
	if err != nil {
		t.Fatal(err)
	}
	want := netip.MustParseAddrPort(c.LocalAddr().String())
	if gotTx != tx || addr != want {
		t.Fatalf("got %v %v, want %v %v", gotTx, addr, tx, want)
	}
}
