package derpclient

import (
	"context"
	"crypto/rand"
	"errors"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/coder/websocket"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/key"
)

// TestDialRealServer tests Dial with a real DERP server.
func TestDialRealServer(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	priv := key.NewPrivate()
	srv, url := derpserver.NewServer(derpserver.Config{RegionID: 42, RegionCode: "test"}), ""
	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, srv)
	hs := httptest.NewServer(mux)
	defer hs.Close()
	url = hs.URL + derpproto.Path

	c, err := Dial(ctx, url, priv, Options{})
	if err != nil {
		t.Fatalf("Dial failed: %v", err)
	}
	t.Cleanup(func() { c.Close() })

	if c.PublicKey() != priv.Public() {
		t.Fatalf("PublicKey = %v, want %v", c.PublicKey(), priv.Public())
	}
	if c.ServerPublicKey() != srv.PublicKey() {
		t.Fatalf("ServerPublicKey = %v, want %v", c.ServerPublicKey(), srv.PublicKey())
	}
	info := c.ServerInfo()
	if info.Version != derpproto.ProtocolVersion {
		t.Fatalf("ServerInfo.Version = %d, want %d", info.Version, derpproto.ProtocolVersion)
	}
	if info.RegionID != 42 {
		t.Fatalf("ServerInfo.RegionID = %d, want 42", info.RegionID)
	}

	// Ping -> Pong
	if err := c.Ping(42); err != nil {
		t.Fatalf("Ping failed: %v", err)
	}
	got, err := c.Recv()
	if err != nil {
		t.Fatalf("Recv failed: %v", err)
	}
	pong, ok := got.(*Pong)
	if !ok {
		t.Fatalf("got %T, want *Pong", got)
	}
	if pong.Data != 42 {
		t.Fatalf("Pong.Data = %d, want 42", pong.Data)
	}

	// Close then Recv should error
	if err := c.Close(); err != nil {
		t.Fatalf("Close failed: %v", err)
	}
	_, err = c.Recv()
	if err == nil {
		t.Fatal("Recv after Close should error")
	}
}

// TestDialFakeServerInvalidServerHello tests Dial with a fake server that sends invalid ServerHello.
func TestDialFakeServerInvalidServerHello(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
			Subprotocols: []string{derpproto.Subprotocol},
		})
		if err != nil {
			return
		}
		defer conn.Close(websocket.StatusProtocolError, "bad hello")
		// Send invalid ServerHello (wrong length)
		_ = conn.Write(ctx, websocket.MessageBinary, []byte{byte(derpproto.FrameServerHello), 0, 1, 2, 3})
	}))
	defer ts.Close()

	wsURL := "ws" + ts.URL[4:] + derpproto.Path // convert http to ws
	_, err := Dial(ctx, wsURL, key.NewPrivate(), Options{})
	if err == nil {
		t.Fatal("Dial should fail with invalid ServerHello")
	}
}

// TestDialFakeServerAfterHandshake tests various frame sequences after handshake.
func TestDialFakeServerAfterHandshake(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	priv := key.NewPrivate()
	serverPriv := key.NewPrivate()

	var receivedFrames [][]byte
	var sentPong bool
	var srcKey key.Public

	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
			Subprotocols: []string{derpproto.Subprotocol},
		})
		if err != nil {
			return
		}
		defer conn.Close(websocket.StatusNormalClosure, "")

		// Send ServerHello
		challenge := [derpproto.ChallengeLen]byte{}
		if _, err := rand.Read(challenge[:]); err != nil {
			return
		}
		hello := derpproto.EncodeServerHello(serverPriv.Public(), challenge)
		if err := conn.Write(ctx, websocket.MessageBinary, hello); err != nil {
			return
		}

		// Read ClientHello
		_, clientHello, err := conn.Read(ctx)
		if err != nil {
			return
		}
		// Verify client hello (optional)
		_, _, err = derpproto.DecodeClientHello(clientHello, serverPriv, challenge)
		if err != nil {
			return
		}

		// Send ServerReady
		ready := derpproto.EncodeServerReady(derpproto.ServerInfo{
			Version:  derpproto.ProtocolVersion,
			RegionID: 99,
		})
		if err := conn.Write(ctx, websocket.MessageBinary, ready); err != nil {
			return
		}

		// Now send: empty frame, unknown type (0x7f), FramePing(7), FrameRecvPacket
		// Empty frame
		if err := conn.Write(ctx, websocket.MessageBinary, []byte{}); err != nil {
			return
		}
		// Unknown frame type 0x7f
		if err := conn.Write(ctx, websocket.MessageBinary, []byte{0x7f, 1, 2, 3}); err != nil {
			return
		}
		// FramePing(7) - client should respond with Pong(7)
		pingFrame := derpproto.EncodePing(derpproto.FramePing, 7)
		if err := conn.Write(ctx, websocket.MessageBinary, pingFrame); err != nil {
			return
		}
		// FrameRecvPacket
		srcKey = key.NewPrivate().Public()
		pkt := derpproto.EncodeKeyed(derpproto.FrameRecvPacket, srcKey, []byte("test-packet"))
		if err := conn.Write(ctx, websocket.MessageBinary, pkt); err != nil {
			return
		}

		// Read client's response (should be Pong for the Ping)
		_, resp, err := conn.Read(ctx)
		if err != nil {
			return
		}
		if len(resp) >= 1 && derpproto.FrameType(resp[0]) == derpproto.FramePong {
			data, _ := derpproto.DecodePing(resp)
			if data == 7 {
				sentPong = true
			}
		}
		receivedFrames = append(receivedFrames, resp)
	}))
	defer ts.Close()

	wsURL := "ws" + ts.URL[4:] + derpproto.Path
	c, err := Dial(ctx, wsURL, priv, Options{ServerKey: serverPriv.Public()})
	if err != nil {
		t.Fatalf("Dial failed: %v", err)
	}
	t.Cleanup(func() { c.Close() })

	// Recv should skip empty frame and unknown frame, then handle Ping (respond with Pong),
	// then return ReceivedPacket
	got, err := c.Recv()
	if err != nil {
		t.Fatalf("Recv failed: %v", err)
	}
	rp, ok := got.(*ReceivedPacket)
	if !ok {
		t.Fatalf("first Recv got %T, want *ReceivedPacket", got)
	}
	if rp.Source != srcKey || string(rp.Data) != "test-packet" {
		t.Fatalf("ReceivedPacket = %v %q, want %v %q", rp.Source, rp.Data, srcKey, "test-packet")
	}

	if !sentPong {
		t.Fatal("server did not receive Pong(7) from client")
	}
}

// TestDialFakeServerErrorFrame tests Recv when server sends EncodeError.
func TestDialFakeServerErrorFrame(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	priv := key.NewPrivate()
	serverPriv := key.NewPrivate()

	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
			Subprotocols: []string{derpproto.Subprotocol},
		})
		if err != nil {
			return
		}
		defer conn.Close(websocket.StatusNormalClosure, "")

		challenge := [derpproto.ChallengeLen]byte{}
		if _, err := rand.Read(challenge[:]); err != nil {
			return
		}
		hello := derpproto.EncodeServerHello(serverPriv.Public(), challenge)
		if err := conn.Write(ctx, websocket.MessageBinary, hello); err != nil {
			return
		}

		_, clientHello, err := conn.Read(ctx)
		if err != nil {
			return
		}
		_, _, err = derpproto.DecodeClientHello(clientHello, serverPriv, challenge)
		if err != nil {
			return
		}

		ready := derpproto.EncodeServerReady(derpproto.ServerInfo{
			Version: derpproto.ProtocolVersion,
		})
		if err := conn.Write(ctx, websocket.MessageBinary, ready); err != nil {
			return
		}

		// Send EncodeError("kapali")
		errFrame := derpproto.EncodeError("kapali")
		if err := conn.Write(ctx, websocket.MessageBinary, errFrame); err != nil {
			return
		}
	}))
	defer ts.Close()

	wsURL := "ws" + ts.URL[4:] + derpproto.Path
	c, err := Dial(ctx, wsURL, priv, Options{ServerKey: serverPriv.Public()})
	if err != nil {
		t.Fatalf("Dial failed: %v", err)
	}
	t.Cleanup(func() { c.Close() })

	_, err = c.Recv()
	if err == nil {
		t.Fatal("Recv should error after Error frame")
	}
	if !errors.Is(err, context.Canceled) && !contains(err.Error(), "kapali") {
		t.Fatalf("Recv error = %v, want error containing 'kapali'", err)
	}
}

// TestDialFakeServerPeerGone tests Recv when server sends FramePeerGone.
func TestDialFakeServerPeerGone(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	priv := key.NewPrivate()
	serverPriv := key.NewPrivate()
	targetKey := key.NewPrivate().Public()

	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
			Subprotocols: []string{derpproto.Subprotocol},
		})
		if err != nil {
			return
		}
		defer conn.Close(websocket.StatusNormalClosure, "")

		challenge := [derpproto.ChallengeLen]byte{}
		if _, err := rand.Read(challenge[:]); err != nil {
			return
		}
		hello := derpproto.EncodeServerHello(serverPriv.Public(), challenge)
		if err := conn.Write(ctx, websocket.MessageBinary, hello); err != nil {
			return
		}

		_, clientHello, err := conn.Read(ctx)
		if err != nil {
			return
		}
		_, _, err = derpproto.DecodeClientHello(clientHello, serverPriv, challenge)
		if err != nil {
			return
		}

		ready := derpproto.EncodeServerReady(derpproto.ServerInfo{
			Version: derpproto.ProtocolVersion,
		})
		if err := conn.Write(ctx, websocket.MessageBinary, ready); err != nil {
			return
		}

		// Send FramePeerGone with targetKey and reason PeerGoneDisconnected (1)
		pgFrame := derpproto.EncodePeerGone(targetKey, derpproto.PeerGoneDisconnected)
		if err := conn.Write(ctx, websocket.MessageBinary, pgFrame); err != nil {
			return
		}
	}))
	defer ts.Close()

	wsURL := "ws" + ts.URL[4:] + derpproto.Path
	c, err := Dial(ctx, wsURL, priv, Options{ServerKey: serverPriv.Public()})
	if err != nil {
		t.Fatalf("Dial failed: %v", err)
	}
	t.Cleanup(func() { c.Close() })

	got, err := c.Recv()
	if err != nil {
		t.Fatalf("Recv failed: %v", err)
	}
	pg, ok := got.(*PeerGone)
	if !ok {
		t.Fatalf("got %T, want *PeerGone", got)
	}
	if pg.Key != targetKey {
		t.Fatalf("PeerGone.Key = %v, want %v", pg.Key, targetKey)
	}
	if pg.Reason != derpproto.PeerGoneDisconnected {
		t.Fatalf("PeerGone.Reason = %d, want %d", pg.Reason, derpproto.PeerGoneDisconnected)
	}
}

func contains(s, substr string) bool {
	return len(s) >= len(substr) && (s == substr || len(s) > len(substr) && findSubstring(s, substr))
}

func findSubstring(s, substr string) bool {
	for i := 0; i <= len(s)-len(substr); i++ {
		if s[i:i+len(substr)] == substr {
			return true
		}
	}
	return false
}
