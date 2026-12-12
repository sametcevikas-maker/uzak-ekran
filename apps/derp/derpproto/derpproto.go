// Package derpproto defines the wire protocol between mesh nodes and the
// UzakEkran DERP relay.
//
// DERP ("Designated Encrypted Relay for Packets") relays packets between
// nodes that cannot reach each other directly over UDP. The relay never sees
// plaintext: it carries WireGuard packets (already encrypted end to end) and
// disco messages (sealed with NaCl box). Packets are addressed by the
// recipient's node public key.
//
// Transport: one WebSocket connection per node (path Path, subprotocol
// Subprotocol), normally over TLS. Every WebSocket binary message carries
// exactly one frame: a one-byte FrameType followed by the frame body.
//
// Handshake:
//
//	server -> client  ServerHello  version(1) | server public key(32) | challenge(32)
//	client -> server  ClientHello  client public key(32) | nonce(24) | box(challenge | ClientInfo JSON)
//	server -> client  ServerReady  ServerInfo JSON
//
// The box is sealed with the client's private key to the server's public key,
// so opening it proves that the client holds the private key for the public
// key it claims. After ServerReady both sides exchange the remaining frames.
package derpproto

import (
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"

	"uzek.local/derp/key"
)

const (
	// ProtocolVersion is the version carried in ServerHello and ClientInfo.
	ProtocolVersion = 1
	// Path is the HTTP path of the DERP WebSocket endpoint.
	Path = "/derp"
	// Subprotocol is the WebSocket subprotocol name.
	Subprotocol = "uzakmesh-derp-v1"
	// MaxPacketSize is the largest packet payload a node may send. WireGuard
	// packets are at most the tunnel MTU plus 32 bytes.
	MaxPacketSize = 16 << 10
	// MaxFrameSize bounds a whole frame (type + key + payload).
	MaxFrameSize = 1 + key.Len + MaxPacketSize
	// ChallengeLen is the length of the server's handshake challenge.
	ChallengeLen = 32
)

// FrameType is the first byte of every frame.
type FrameType byte

// Frame types.
const (
	FrameServerHello FrameType = 0x01
	FrameClientHello FrameType = 0x02
	FrameServerReady FrameType = 0x03
	FrameSendPacket  FrameType = 0x04 // client -> server: dst key | payload
	FrameRecvPacket  FrameType = 0x05 // server -> client: src key | payload
	FramePing        FrameType = 0x06 // either way: 8 bytes, answered with Pong
	FramePong        FrameType = 0x07 // 8 bytes echoed from the Ping
	FramePeerGone    FrameType = 0x08 // server -> client: key | reason(1)
	FrameError       FrameType = 0x09 // server -> client: UTF-8 reason, then close
)

// PeerGone reasons.
const (
	// PeerGoneNotHere means the destination is not connected to this server.
	PeerGoneNotHere byte = 0
	// PeerGoneDisconnected means the peer was connected and has left.
	PeerGoneDisconnected byte = 1
)

// ClientInfo is sent (sealed) inside ClientHello.
type ClientInfo struct {
	Version int `json:"version"`
	// Token is an optional credential (a control plane node token) for
	// servers that only relay for registered nodes.
	Token string `json:"token,omitempty"`
}

// ServerInfo is sent in ServerReady.
type ServerInfo struct {
	Version  int    `json:"version"`
	RegionID int    `json:"region_id,omitempty"`
	Region   string `json:"region,omitempty"`
}

// ErrMalformed is returned for frames that cannot be decoded.
var ErrMalformed = errors.New("derp: malformed frame")

// EncodeServerHello builds a ServerHello frame.
func EncodeServerHello(serverPub key.Public, challenge [ChallengeLen]byte) []byte {
	b := make([]byte, 0, 2+key.Len+ChallengeLen)
	b = append(b, byte(FrameServerHello), ProtocolVersion)
	b = append(b, serverPub[:]...)
	return append(b, challenge[:]...)
}

// DecodeServerHello parses a ServerHello frame.
func DecodeServerHello(f []byte) (version byte, serverPub key.Public, challenge [ChallengeLen]byte, err error) {
	if len(f) != 2+key.Len+ChallengeLen || FrameType(f[0]) != FrameServerHello {
		err = fmt.Errorf("%w: bad ServerHello", ErrMalformed)
		return
	}
	version = f[1]
	copy(serverPub[:], f[2:2+key.Len])
	copy(challenge[:], f[2+key.Len:])
	return
}

// EncodeClientHello builds a ClientHello frame that proves possession of
// priv to the server holding serverPub's private key.
func EncodeClientHello(priv key.Private, serverPub key.Public, challenge [ChallengeLen]byte, info ClientInfo) ([]byte, error) {
	infoJSON, err := json.Marshal(info)
	if err != nil {
		return nil, err
	}
	msg := make([]byte, 0, ChallengeLen+len(infoJSON))
	msg = append(msg, challenge[:]...)
	msg = append(msg, infoJSON...)
	sealed, err := priv.Seal(serverPub, msg)
	if err != nil {
		return nil, fmt.Errorf("derp: unusable server key: %w", err)
	}
	pub := priv.Public()
	b := make([]byte, 0, 1+key.Len+len(sealed))
	b = append(b, byte(FrameClientHello))
	b = append(b, pub[:]...)
	return append(b, sealed...), nil
}

// DecodeClientHello opens a ClientHello with the server's private key and
// checks the challenge. It returns the authenticated client key.
func DecodeClientHello(f []byte, serverPriv key.Private, challenge [ChallengeLen]byte) (key.Public, ClientInfo, error) {
	var clientPub key.Public
	if len(f) < 1+key.Len || FrameType(f[0]) != FrameClientHello {
		return clientPub, ClientInfo{}, fmt.Errorf("%w: bad ClientHello", ErrMalformed)
	}
	copy(clientPub[:], f[1:1+key.Len])
	msg, ok := serverPriv.Open(clientPub, f[1+key.Len:])
	if !ok || len(msg) < ChallengeLen {
		return clientPub, ClientInfo{}, errors.New("derp: client failed key proof")
	}
	var got [ChallengeLen]byte
	copy(got[:], msg[:ChallengeLen])
	if got != challenge {
		return clientPub, ClientInfo{}, errors.New("derp: client answered a different challenge")
	}
	var info ClientInfo
	if err := json.Unmarshal(msg[ChallengeLen:], &info); err != nil {
		return clientPub, ClientInfo{}, fmt.Errorf("%w: bad ClientInfo: %v", ErrMalformed, err)
	}
	return clientPub, info, nil
}

// EncodeServerReady builds a ServerReady frame.
func EncodeServerReady(info ServerInfo) []byte {
	j, _ := json.Marshal(info)
	return append([]byte{byte(FrameServerReady)}, j...)
}

// DecodeServerReady parses a ServerReady frame.
func DecodeServerReady(f []byte) (ServerInfo, error) {
	var info ServerInfo
	if len(f) < 1 || FrameType(f[0]) != FrameServerReady {
		return info, fmt.Errorf("%w: bad ServerReady", ErrMalformed)
	}
	if err := json.Unmarshal(f[1:], &info); err != nil {
		return info, fmt.Errorf("%w: bad ServerInfo: %v", ErrMalformed, err)
	}
	return info, nil
}

// EncodeKeyed builds a frame of type t carrying k followed by payload
// (SendPacket, RecvPacket).
func EncodeKeyed(t FrameType, k key.Public, payload []byte) []byte {
	b := make([]byte, 1+key.Len+len(payload))
	b[0] = byte(t)
	copy(b[1:], k[:])
	copy(b[1+key.Len:], payload)
	return b
}

// DecodeKeyed splits a SendPacket or RecvPacket frame. The payload aliases f.
func DecodeKeyed(f []byte) (key.Public, []byte, error) {
	var k key.Public
	if len(f) < 1+key.Len {
		return k, nil, fmt.Errorf("%w: short packet frame", ErrMalformed)
	}
	if len(f)-1-key.Len > MaxPacketSize {
		return k, nil, fmt.Errorf("%w: packet too large", ErrMalformed)
	}
	copy(k[:], f[1:1+key.Len])
	return k, f[1+key.Len:], nil
}

// EncodePing builds a Ping (or, with t = FramePong, a Pong) frame.
func EncodePing(t FrameType, data uint64) []byte {
	b := make([]byte, 9)
	b[0] = byte(t)
	binary.BigEndian.PutUint64(b[1:], data)
	return b
}

// DecodePing returns the data of a Ping or Pong frame.
func DecodePing(f []byte) (uint64, error) {
	if len(f) != 9 {
		return 0, fmt.Errorf("%w: bad ping", ErrMalformed)
	}
	return binary.BigEndian.Uint64(f[1:]), nil
}

// EncodePeerGone builds a PeerGone frame.
func EncodePeerGone(k key.Public, reason byte) []byte {
	b := make([]byte, 2+key.Len)
	b[0] = byte(FramePeerGone)
	copy(b[1:], k[:])
	b[1+key.Len] = reason
	return b
}

// DecodePeerGone parses a PeerGone frame.
func DecodePeerGone(f []byte) (key.Public, byte, error) {
	var k key.Public
	if len(f) != 2+key.Len {
		return k, 0, fmt.Errorf("%w: bad PeerGone", ErrMalformed)
	}
	copy(k[:], f[1:1+key.Len])
	return k, f[1+key.Len], nil
}

// EncodeError builds an Error frame.
func EncodeError(reason string) []byte {
	return append([]byte{byte(FrameError)}, reason...)
}
