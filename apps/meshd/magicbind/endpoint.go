package magicbind

import (
	"net/netip"

	"golang.zx2c4.com/wireguard/conn"

	"uzek.local/derp/key"
)

// Endpoint is the WireGuard endpoint of a configured peer. WireGuard sends
// every packet for the peer to this one object and Bind.Send picks the path
// (direct UDP or DERP). Its text form (UAPI "endpoint=") is the peer's node
// key in hex.
type Endpoint struct {
	key key.Public
	hex string
}

var _ conn.Endpoint = (*Endpoint)(nil)

// NodeKey returns the peer's node key.
func (e *Endpoint) NodeKey() key.Public { return e.key }

func (e *Endpoint) ClearSrc()           {}
func (e *Endpoint) SrcToString() string { return "" }
func (e *Endpoint) DstToString() string { return e.hex }
func (e *Endpoint) DstToBytes() []byte  { return e.key[:] }
func (e *Endpoint) DstIP() netip.Addr   { return netip.Addr{} }
func (e *Endpoint) SrcIP() netip.Addr   { return netip.Addr{} }

// udpEndpoint marks a packet received directly over UDP. WireGuard uses it
// only for handshake rate limiting and cookies: roaming is disabled, so it
// never replaces a peer's Endpoint.
type udpEndpoint struct{ ap netip.AddrPort }

func (e *udpEndpoint) ClearSrc()           {}
func (e *udpEndpoint) SrcToString() string { return "" }
func (e *udpEndpoint) DstToString() string { return e.ap.String() }
func (e *udpEndpoint) DstToBytes() []byte {
	b, _ := e.ap.MarshalBinary()
	return b
}
func (e *udpEndpoint) DstIP() netip.Addr { return e.ap.Addr() }
func (e *udpEndpoint) SrcIP() netip.Addr { return netip.Addr{} }

// derpEndpoint marks a packet received through a DERP relay.
type derpEndpoint struct{ key key.Public }

func (e *derpEndpoint) ClearSrc()           {}
func (e *derpEndpoint) SrcToString() string { return "" }
func (e *derpEndpoint) DstToString() string { return "derp:" + e.key.Hex() }
func (e *derpEndpoint) DstToBytes() []byte  { return e.key[:] }
func (e *derpEndpoint) DstIP() netip.Addr   { return netip.Addr{} }
func (e *derpEndpoint) SrcIP() netip.Addr   { return netip.Addr{} }
