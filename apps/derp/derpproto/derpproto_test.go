package derpproto

import (
	"bytes"
	"errors"
	"testing"

	"uzek.local/derp/key"
)

func challenge(b byte) [ChallengeLen]byte {
	var c [ChallengeLen]byte
	for i := range c {
		c[i] = b + byte(i)
	}
	return c
}

func TestServerHelloRoundTrip(t *testing.T) {
	pub := key.NewPrivate().Public()
	ch := challenge(7)
	v, gotPub, gotCh, err := DecodeServerHello(EncodeServerHello(pub, ch))
	if err != nil {
		t.Fatal(err)
	}
	if v != ProtocolVersion || gotPub != pub || gotCh != ch {
		t.Fatalf("got version %d key %v challenge %v", v, gotPub, gotCh)
	}
}

func TestServerHelloRejectsBadFrames(t *testing.T) {
	good := EncodeServerHello(key.NewPrivate().Public(), challenge(1))
	wrongType := bytes.Clone(good)
	wrongType[0] = byte(FrameServerReady)
	for name, f := range map[string][]byte{
		"empty":      nil,
		"short":      good[:len(good)-1],
		"long":       append(bytes.Clone(good), 0),
		"wrong type": wrongType,
	} {
		if _, _, _, err := DecodeServerHello(f); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestClientHelloRoundTrip(t *testing.T) {
	server, client := key.NewPrivate(), key.NewPrivate()
	ch := challenge(3)
	f, err := EncodeClientHello(client, server.Public(), ch, ClientInfo{Version: ProtocolVersion, Token: "tok-1"})
	if err != nil {
		t.Fatal(err)
	}
	pub, info, err := DecodeClientHello(f, server, ch)
	if err != nil {
		t.Fatal(err)
	}
	if pub != client.Public() {
		t.Fatalf("client key %v, want %v", pub, client.Public())
	}
	if info.Version != ProtocolVersion || info.Token != "tok-1" {
		t.Fatalf("info = %+v", info)
	}
}

func TestClientHelloRejectsForgeries(t *testing.T) {
	server, client, other := key.NewPrivate(), key.NewPrivate(), key.NewPrivate()
	ch := challenge(5)
	good, err := EncodeClientHello(client, server.Public(), ch, ClientInfo{Version: 1})
	if err != nil {
		t.Fatal(err)
	}

	otherChallenge, _ := EncodeClientHello(client, server.Public(), challenge(6), ClientInfo{Version: 1})
	otherServer, _ := EncodeClientHello(client, other.Public(), ch, ClientInfo{Version: 1})
	tampered := bytes.Clone(good)
	tampered[len(tampered)-1] ^= 1
	// Claims another node's key while the box is sealed with client's key:
	// the key proof must fail, or anyone could relay as any node.
	stolenKey := bytes.Clone(good)
	otherPub := other.Public()
	copy(stolenKey[1:], otherPub[:])

	cases := map[string][]byte{
		"different challenge": otherChallenge,
		"sealed to other key": otherServer,
		"tampered box":        tampered,
		"claims another key":  stolenKey,
		"no box":              good[:1+key.Len],
		"short":               good[:key.Len],
		"wrong type":          append([]byte{byte(FrameServerHello)}, good[1:]...),
		"empty":               nil,
	}
	for name, f := range cases {
		if pub, _, err := DecodeClientHello(f, server, ch); err == nil {
			t.Errorf("%s: accepted as %v", name, pub)
		}
	}
	for _, name := range []string{"short", "wrong type", "empty"} {
		if _, _, err := DecodeClientHello(cases[name], server, ch); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestClientHelloRejectsBadClientInfo(t *testing.T) {
	server, client := key.NewPrivate(), key.NewPrivate()
	ch := challenge(9)
	sealed, err := client.Seal(server.Public(), append(ch[:], "{not json"...))
	if err != nil {
		t.Fatal(err)
	}
	pub := client.Public()
	f := append(append([]byte{byte(FrameClientHello)}, pub[:]...), sealed...)
	if _, _, err := DecodeClientHello(f, server, ch); !errors.Is(err, ErrMalformed) {
		t.Fatalf("err = %v, want ErrMalformed", err)
	}
}

func TestServerReadyRoundTrip(t *testing.T) {
	want := ServerInfo{Version: 1, RegionID: 4, Region: "ist"}
	got, err := DecodeServerReady(EncodeServerReady(want))
	if err != nil || got != want {
		t.Fatalf("got %+v, %v", got, err)
	}
	for name, f := range map[string][]byte{
		"empty":      nil,
		"bad json":   append([]byte{byte(FrameServerReady)}, "{"...),
		"wrong type": append([]byte{byte(FrameError)}, "{}"...),
	} {
		if _, err := DecodeServerReady(f); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestKeyedRoundTrip(t *testing.T) {
	k := key.NewPrivate().Public()
	full := bytes.Repeat([]byte{0xab}, MaxPacketSize)
	for _, payload := range [][]byte{{}, []byte("wireguard"), full} {
		for _, ft := range []FrameType{FrameSendPacket, FrameRecvPacket} {
			f := EncodeKeyed(ft, k, payload)
			if FrameType(f[0]) != ft {
				t.Fatalf("type %x", f[0])
			}
			gotKey, gotPayload, err := DecodeKeyed(f)
			if err != nil {
				t.Fatalf("%d bytes: %v", len(payload), err)
			}
			if gotKey != k || !bytes.Equal(gotPayload, payload) {
				t.Fatalf("%d bytes: round trip changed the frame", len(payload))
			}
		}
	}
	if len(EncodeKeyed(FrameSendPacket, k, full)) != MaxFrameSize {
		t.Fatal("a full packet frame is not MaxFrameSize")
	}
}

func TestKeyedRejectsBadFrames(t *testing.T) {
	k := key.NewPrivate().Public()
	tooBig := EncodeKeyed(FrameSendPacket, k, make([]byte, MaxPacketSize+1))
	for name, f := range map[string][]byte{
		"empty":     nil,
		"short key": make([]byte, key.Len),
		"too large": tooBig,
	} {
		if _, _, err := DecodeKeyed(f); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestPingPong(t *testing.T) {
	for _, ft := range []FrameType{FramePing, FramePong} {
		f := EncodePing(ft, 0x0102030405060708)
		if FrameType(f[0]) != ft {
			t.Fatalf("type %x", f[0])
		}
		got, err := DecodePing(f)
		if err != nil || got != 0x0102030405060708 {
			t.Fatalf("got %x, %v", got, err)
		}
	}
	for _, n := range []int{0, 8, 10} {
		if _, err := DecodePing(make([]byte, n)); !errors.Is(err, ErrMalformed) {
			t.Errorf("%d bytes: err = %v, want ErrMalformed", n, err)
		}
	}
}

func TestPeerGone(t *testing.T) {
	k := key.NewPrivate().Public()
	for _, reason := range []byte{PeerGoneNotHere, PeerGoneDisconnected} {
		gotKey, gotReason, err := DecodePeerGone(EncodePeerGone(k, reason))
		if err != nil || gotKey != k || gotReason != reason {
			t.Fatalf("reason %d: got %v %d %v", reason, gotKey, gotReason, err)
		}
	}
	good := EncodePeerGone(k, PeerGoneNotHere)
	for name, f := range map[string][]byte{"short": good[:len(good)-1], "long": append(bytes.Clone(good), 0), "empty": nil} {
		if _, _, err := DecodePeerGone(f); !errors.Is(err, ErrMalformed) {
			t.Errorf("%s: err = %v, want ErrMalformed", name, err)
		}
	}
}

func TestEncodeError(t *testing.T) {
	f := EncodeError("bad token")
	if FrameType(f[0]) != FrameError || string(f[1:]) != "bad token" {
		t.Fatalf("frame %q", f)
	}
}

// The fuzz targets check that no frame a peer can send makes a decoder
// panic. go test runs only the seeds; run one with
// go test -run=^$ -fuzz=^FuzzDecodeKeyed$ -fuzztime=60s ./derpproto/

func FuzzDecodeServerHello(f *testing.F) {
	f.Add(EncodeServerHello(key.NewPrivate().Public(), challenge(1)))
	f.Add([]byte{byte(FrameServerHello)})
	f.Add([]byte{})
	f.Fuzz(func(t *testing.T, b []byte) { _, _, _, _ = DecodeServerHello(b) })
}

func FuzzDecodeClientHello(f *testing.F) {
	server, client := key.NewPrivate(), key.NewPrivate()
	ch := challenge(2)
	good, err := EncodeClientHello(client, server.Public(), ch, ClientInfo{Version: 1, Token: "t"})
	if err != nil {
		f.Fatal(err)
	}
	f.Add(good)
	f.Add(good[:1+key.Len])
	f.Add([]byte{byte(FrameClientHello)})
	f.Fuzz(func(t *testing.T, b []byte) {
		pub, _, err := DecodeClientHello(b, server, ch)
		// Only the real client's key can pass the proof.
		if err == nil && pub != client.Public() {
			t.Fatalf("accepted a forged client key %v", pub)
		}
	})
}

func FuzzDecodeServerReady(f *testing.F) {
	f.Add(EncodeServerReady(ServerInfo{Version: 1, RegionID: 1, Region: "fra"}))
	f.Add([]byte{byte(FrameServerReady)})
	f.Add([]byte{byte(FrameServerReady), '{'})
	f.Fuzz(func(t *testing.T, b []byte) { _, _ = DecodeServerReady(b) })
}

func FuzzDecodeKeyed(f *testing.F) {
	k := key.NewPrivate().Public()
	f.Add(EncodeKeyed(FrameSendPacket, k, []byte("payload")))
	f.Add(EncodeKeyed(FrameRecvPacket, k, nil))
	f.Add([]byte{byte(FrameSendPacket)})
	f.Fuzz(func(t *testing.T, b []byte) {
		_, payload, err := DecodeKeyed(b)
		if err == nil && len(payload) > MaxPacketSize {
			t.Fatalf("accepted a %d byte payload", len(payload))
		}
	})
}

func FuzzDecodePeerGone(f *testing.F) {
	f.Add(EncodePeerGone(key.NewPrivate().Public(), PeerGoneDisconnected))
	f.Add([]byte{byte(FramePeerGone)})
	f.Fuzz(func(t *testing.T, b []byte) { _, _, _ = DecodePeerGone(b) })
}
