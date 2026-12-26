// Package derpclient is the node side of the DERP protocol (see derpproto).
package derpclient

import (
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"net"
	"net/http"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/key"
)

// Options configures Dial.
type Options struct {
	// TLSConfig is used for wss/https URLs. Nil means the system defaults.
	TLSConfig *tls.Config
	// Token is passed to servers that only relay for registered nodes.
	Token string
	// ServerKey, when set, must match the server's public key.
	ServerKey key.Public
	// WriteTimeout bounds each frame write (default 5 s).
	WriteTimeout time.Duration
}

// ReceivedPacket is a packet relayed from another node.
type ReceivedPacket struct {
	Source key.Public
	Data   []byte
}

// PeerGone tells that a destination is not (or no longer) on the server.
type PeerGone struct {
	Key    key.Public
	Reason byte
}

// Pong answers a Ping sent with Client.Ping.
type Pong struct{ Data uint64 }

// Client is one authenticated connection to a DERP server. Send, Ping and
// Close may be called from any goroutine; Recv from a single goroutine.
type Client struct {
	conn      *websocket.Conn
	local     netip.Addr
	pub       key.Public
	serverKey key.Public
	info      derpproto.ServerInfo
	wt        time.Duration

	closeOnce sync.Once
	ctx       context.Context
	cancel    context.CancelFunc
}

// Dial connects to the DERP server at url (http, https, ws or wss; the path
// is usually derpproto.Path) and authenticates as priv.
func Dial(ctx context.Context, url string, priv key.Private, opts Options) (*Client, error) {
	var local atomic.Pointer[netip.Addr] // of the last TCP connection made: the one in use
	dialer := &net.Dialer{Timeout: 30 * time.Second, KeepAlive: 30 * time.Second}
	httpClient := &http.Client{
		Transport: &http.Transport{
			Proxy: http.ProxyFromEnvironment,
			DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
				c, err := dialer.DialContext(ctx, network, addr)
				if err == nil {
					if ta, ok := c.LocalAddr().(*net.TCPAddr); ok {
						a := ta.AddrPort().Addr().Unmap()
						local.Store(&a)
					}
				}
				return c, err
			},
			TLSClientConfig:   opts.TLSConfig,
			ForceAttemptHTTP2: false,
		},
	}
	conn, _, err := websocket.Dial(ctx, url, &websocket.DialOptions{
		HTTPClient:   httpClient,
		Subprotocols: []string{derpproto.Subprotocol},
	})
	if err != nil {
		return nil, fmt.Errorf("derp dial %s: %w", url, err)
	}
	conn.SetReadLimit(derpproto.MaxFrameSize)

	fail := func(err error) (*Client, error) {
		conn.Close(websocket.StatusProtocolError, "handshake failed")
		return nil, err
	}

	_, hello, err := conn.Read(ctx)
	if err != nil {
		return fail(fmt.Errorf("derp: reading ServerHello: %w", err))
	}
	version, serverPub, challenge, err := derpproto.DecodeServerHello(hello)
	if err != nil {
		return fail(err)
	}
	if version != derpproto.ProtocolVersion {
		return fail(fmt.Errorf("derp: server speaks version %d, want %d", version, derpproto.ProtocolVersion))
	}
	if !opts.ServerKey.IsZero() && opts.ServerKey != serverPub {
		return fail(errors.New("derp: server key does not match the pinned key"))
	}
	ch, err := derpproto.EncodeClientHello(priv, serverPub, challenge, derpproto.ClientInfo{
		Version: derpproto.ProtocolVersion,
		Token:   opts.Token,
	})
	if err != nil {
		return fail(err)
	}
	if err := conn.Write(ctx, websocket.MessageBinary, ch); err != nil {
		return fail(fmt.Errorf("derp: sending ClientHello: %w", err))
	}
	_, ready, err := conn.Read(ctx)
	if err != nil {
		return fail(fmt.Errorf("derp: reading ServerReady: %w", err))
	}
	if len(ready) > 0 && derpproto.FrameType(ready[0]) == derpproto.FrameError {
		return fail(fmt.Errorf("derp: server refused: %s", ready[1:]))
	}
	info, err := derpproto.DecodeServerReady(ready)
	if err != nil {
		return fail(err)
	}

	wt := opts.WriteTimeout
	if wt <= 0 {
		wt = 5 * time.Second
	}
	cctx, cancel := context.WithCancel(context.Background())
	var localAddr netip.Addr
	if a := local.Load(); a != nil {
		localAddr = *a
	}
	return &Client{
		conn:      conn,
		local:     localAddr,
		pub:       priv.Public(),
		serverKey: serverPub,
		info:      info,
		wt:        wt,
		ctx:       cctx,
		cancel:    cancel,
	}, nil
}

// PublicKey returns the key this client authenticated as.
func (c *Client) PublicKey() key.Public { return c.pub }

// ServerPublicKey returns the server's key from the handshake.
func (c *Client) ServerPublicKey() key.Public { return c.serverKey }

// LocalAddr returns the local IP address the connection was made from. When
// the machine no longer has it (it moved to another network), the
// connection is dead even though TCP may take minutes to notice.
func (c *Client) LocalAddr() netip.Addr { return c.local }

// ServerInfo returns what the server said about itself.
func (c *Client) ServerInfo() derpproto.ServerInfo { return c.info }

func (c *Client) write(frame []byte) error {
	ctx, cancel := context.WithTimeout(c.ctx, c.wt)
	defer cancel()
	return c.conn.Write(ctx, websocket.MessageBinary, frame)
}

// Send relays pkt to the node with key dst.
func (c *Client) Send(dst key.Public, pkt []byte) error {
	if len(pkt) > derpproto.MaxPacketSize {
		return fmt.Errorf("derp: packet of %d bytes is too large", len(pkt))
	}
	return c.write(derpproto.EncodeKeyed(derpproto.FrameSendPacket, dst, pkt))
}

// Ping asks the server for a Pong carrying data.
func (c *Client) Ping(data uint64) error {
	return c.write(derpproto.EncodePing(derpproto.FramePing, data))
}

// Recv returns the next message: *ReceivedPacket, *PeerGone or *Pong. Pings
// from the server are answered internally.
func (c *Client) Recv() (any, error) {
	for {
		_, f, err := c.conn.Read(c.ctx)
		if err != nil {
			return nil, err
		}
		if len(f) == 0 {
			continue
		}
		switch derpproto.FrameType(f[0]) {
		case derpproto.FrameRecvPacket:
			src, data, err := derpproto.DecodeKeyed(f)
			if err != nil {
				return nil, err
			}
			return &ReceivedPacket{Source: src, Data: data}, nil
		case derpproto.FramePeerGone:
			k, reason, err := derpproto.DecodePeerGone(f)
			if err != nil {
				return nil, err
			}
			return &PeerGone{Key: k, Reason: reason}, nil
		case derpproto.FramePong:
			d, err := derpproto.DecodePing(f)
			if err != nil {
				return nil, err
			}
			return &Pong{Data: d}, nil
		case derpproto.FramePing:
			d, err := derpproto.DecodePing(f)
			if err != nil {
				return nil, err
			}
			if err := c.write(derpproto.EncodePing(derpproto.FramePong, d)); err != nil {
				return nil, err
			}
		case derpproto.FrameError:
			return nil, fmt.Errorf("derp: server closed the connection: %s", f[1:])
		default:
			// Unknown frames are ignored so that servers can add new ones.
		}
	}
}

// Close closes the connection. Recv returns an error afterwards.
func (c *Client) Close() error {
	var err error
	c.closeOnce.Do(func() {
		err = c.conn.Close(websocket.StatusNormalClosure, "")
		c.cancel()
	})
	return err
}

// Abort drops the connection without the closing handshake, for a
// connection that no longer answers (Close would wait for it).
func (c *Client) Abort() {
	c.closeOnce.Do(func() {
		_ = c.conn.CloseNow()
		c.cancel()
	})
}
