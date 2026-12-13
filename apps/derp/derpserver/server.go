// Package derpserver implements the DERP relay (see uzek.local/derp/derpproto)
// and a STUN responder.
package derpserver

import (
	"context"
	"crypto/rand"
	"errors"
	"net"
	"net/http"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"
	"go.uber.org/zap"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/internal/metrics"
	"uzek.local/derp/key"
	"uzek.local/derp/stun"
)

const (
	// sendQueueLen and sendQueueBytes bound the per-client queue of frames
	// waiting to be written. When either is reached, packets are dropped
	// (like a full UDP buffer) so that a slow reader cannot pin memory.
	sendQueueLen   = 512
	sendQueueBytes = 1 << 20
	// idleTimeout closes clients that send nothing (nodes ping every ~20 s).
	idleTimeout = 90 * time.Second
	// handshakeTimeout bounds the key proof.
	handshakeTimeout = 10 * time.Second
	writeTimeout     = 10 * time.Second
	// peerGoneRate and peerGoneBurst rate-limit PeerGone replies per client.
	peerGoneRate  = 20.0
	peerGoneBurst = 40.0
	// minSTUNRequest drops shorter requests so that the responder never
	// sends more than it receives (no reflection amplification).
	minSTUNRequest = 44
)

// VerifyFunc decides whether an authenticated node key may use the relay.
type VerifyFunc func(ctx context.Context, node key.Public, info derpproto.ClientInfo) error

// Config configures a Server.
type Config struct {
	PrivateKey key.Private
	RegionID   int
	RegionCode string
	RegionName string
	// Verify, when set, is called after the key proof. A non-nil error
	// refuses the client.
	Verify VerifyFunc
	Logger *zap.SugaredLogger
}

// Server is a DERP relay. It implements http.Handler for the WebSocket
// endpoint.
type Server struct {
	cfg  Config
	priv key.Private
	pub  key.Public
	log  *zap.SugaredLogger

	mu      sync.RWMutex
	clients map[key.Public]*client
}

type client struct {
	key       key.Public
	conn      *websocket.Conn
	send      chan []byte
	done      chan struct{}
	closeOnce sync.Once
	connected time.Time
	queued    atomic.Int64 // bytes in send

	mu         sync.Mutex
	goneTokens float64
	goneLast   time.Time
}

// NewServer returns a Server. A zero PrivateKey gets a random one.
func NewServer(cfg Config) *Server {
	if cfg.Logger == nil {
		cfg.Logger = zap.NewNop().Sugar()
	}
	priv := cfg.PrivateKey
	if priv.IsZero() {
		priv = key.NewPrivate()
	}
	return &Server{
		cfg:     cfg,
		priv:    priv,
		pub:     priv.Public(),
		log:     cfg.Logger,
		clients: make(map[key.Public]*client),
	}
}

// Reverify checks connected clients with Verify every interval and drops
// those it refuses with ErrNotAllowed (deleted nodes, expired or rotated
// keys). Other errors (the control plane is unreachable) keep clients
// connected. It returns when ctx ends.
func (s *Server) Reverify(ctx context.Context, interval time.Duration) {
	if s.cfg.Verify == nil {
		return
	}
	t := time.NewTicker(interval)
	defer t.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case <-t.C:
		}
		s.mu.RLock()
		clients := make([]*client, 0, len(s.clients))
		for _, c := range s.clients {
			clients = append(clients, c)
		}
		s.mu.RUnlock()
		for _, c := range clients {
			err := s.cfg.Verify(ctx, c.key, derpproto.ClientInfo{})
			if errors.Is(err, ErrNotAllowed) {
				s.log.Infow("DERP client no longer allowed; disconnecting", "node", c.key.ShortString())
				c.close()
			}
		}
	}
}

// PublicKey returns the server's public key.
func (s *Server) PublicKey() key.Public { return s.pub }

// ClientCount returns the number of connected clients.
func (s *Server) ClientCount() int {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return len(s.clients)
}

// ServeHTTP accepts a DERP WebSocket connection.
func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	if r.Header.Get("Upgrade") == "" {
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
		_, _ = w.Write([]byte("UzakEkran DERP relay\n"))
		return
	}
	conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
		Subprotocols: []string{derpproto.Subprotocol},
		// Nodes are not browsers; there is no Origin to check.
		InsecureSkipVerify: true,
	})
	if err != nil {
		s.log.Debugw("websocket accept failed", "remote", r.RemoteAddr, "error", err)
		return
	}
	conn.SetReadLimit(derpproto.MaxFrameSize)
	if conn.Subprotocol() != derpproto.Subprotocol {
		conn.Close(websocket.StatusPolicyViolation, "subprotocol "+derpproto.Subprotocol+" required")
		return
	}

	c, err := s.handshake(r.Context(), conn)
	if err != nil {
		metrics.HandshakeFailures.Inc()
		s.log.Infow("DERP handshake failed", "remote", r.RemoteAddr, "error", err)
		ctx, cancel := context.WithTimeout(context.Background(), time.Second)
		_ = conn.Write(ctx, websocket.MessageBinary, derpproto.EncodeError(err.Error()))
		cancel()
		conn.Close(websocket.StatusPolicyViolation, "handshake failed")
		return
	}
	s.register(c)
	defer s.unregister(c)
	s.log.Infow("DERP client connected", "node", c.key.ShortString(), "remote", r.RemoteAddr)

	go s.writeLoop(c)
	s.readLoop(c)
}

func (s *Server) handshake(ctx context.Context, conn *websocket.Conn) (*client, error) {
	ctx, cancel := context.WithTimeout(ctx, handshakeTimeout)
	defer cancel()

	var challenge [derpproto.ChallengeLen]byte
	if _, err := rand.Read(challenge[:]); err != nil {
		return nil, err
	}
	if err := conn.Write(ctx, websocket.MessageBinary, derpproto.EncodeServerHello(s.pub, challenge)); err != nil {
		return nil, err
	}
	_, f, err := conn.Read(ctx)
	if err != nil {
		return nil, err
	}
	nodeKey, info, err := derpproto.DecodeClientHello(f, s.priv, challenge)
	if err != nil {
		return nil, err
	}
	if s.cfg.Verify != nil {
		if err := s.cfg.Verify(ctx, nodeKey, info); err != nil {
			return nil, errors.New("node not allowed: " + err.Error())
		}
	}
	ready := derpproto.EncodeServerReady(derpproto.ServerInfo{
		Version:  derpproto.ProtocolVersion,
		RegionID: s.cfg.RegionID,
		Region:   s.cfg.RegionCode,
	})
	if err := conn.Write(ctx, websocket.MessageBinary, ready); err != nil {
		return nil, err
	}
	return &client{
		key:        nodeKey,
		conn:       conn,
		send:       make(chan []byte, sendQueueLen),
		done:       make(chan struct{}),
		connected:  time.Now(),
		goneTokens: peerGoneBurst,
		goneLast:   time.Now(),
	}, nil
}

func (s *Server) register(c *client) {
	s.mu.Lock()
	old := s.clients[c.key]
	s.clients[c.key] = c
	s.mu.Unlock()
	if old != nil {
		// The same node reconnected (for example after a network change):
		// the newest connection wins.
		s.log.Infow("DERP client replaced by a newer connection", "node", c.key.ShortString())
		old.enqueue(derpproto.EncodeError("replaced by a newer connection"))
		old.close()
	}
	metrics.ConnectionsTotal.Inc()
	metrics.ActiveConnections.Inc()
}

func (s *Server) unregister(c *client) {
	c.close()
	s.mu.Lock()
	if s.clients[c.key] == c {
		delete(s.clients, c.key)
	}
	s.mu.Unlock()
	metrics.ActiveConnections.Dec()
	metrics.ConnectionDuration.Observe(time.Since(c.connected).Seconds())
	s.log.Infow("DERP client disconnected", "node", c.key.ShortString())
}

func (s *Server) readLoop(c *client) {
	// Stop reading as soon as the client is closed (refused on reverify, replaced by a
	// newer connection). Otherwise the close handshake waits up to 5 s for a peer that
	// does not answer, and the client stays registered (and counted) until then.
	base, stop := context.WithCancel(context.Background())
	defer stop()
	go func() {
		select {
		case <-c.done:
			stop()
		case <-base.Done():
		}
	}()
	for {
		ctx, cancel := context.WithTimeout(base, idleTimeout)
		_, f, err := c.conn.Read(ctx)
		cancel()
		if err != nil {
			return
		}
		if len(f) == 0 {
			continue
		}
		switch derpproto.FrameType(f[0]) {
		case derpproto.FrameSendPacket:
			dst, payload, err := derpproto.DecodeKeyed(f)
			if err != nil {
				return
			}
			s.relay(c, dst, payload)
		case derpproto.FramePing:
			d, err := derpproto.DecodePing(f)
			if err != nil {
				return
			}
			c.enqueue(derpproto.EncodePing(derpproto.FramePong, d))
		case derpproto.FramePong:
			// Answer to a server ping; reading it already reset the idle timer.
		default:
			// Ignore unknown frames for forward compatibility.
		}
	}
}

func (s *Server) relay(src *client, dst key.Public, payload []byte) {
	s.mu.RLock()
	target := s.clients[dst]
	s.mu.RUnlock()
	if target == nil {
		metrics.PacketsDropped.WithLabelValues("not_here").Inc()
		src.peerGone(dst, derpproto.PeerGoneNotHere)
		return
	}
	if !target.enqueue(derpproto.EncodeKeyed(derpproto.FrameRecvPacket, src.key, payload)) {
		metrics.PacketsDropped.WithLabelValues("queue_full").Inc()
		return
	}
	metrics.PacketsRelayed.Inc()
	metrics.BytesRelayed.Add(float64(len(payload)))
}

func (s *Server) writeLoop(c *client) {
	ping := time.NewTicker(30 * time.Second)
	defer ping.Stop()
	var n uint64
	for {
		var frame []byte
		select {
		case <-c.done:
			return
		case frame = <-c.send:
			c.queued.Add(-int64(len(frame)))
		case <-ping.C:
			n++
			frame = derpproto.EncodePing(derpproto.FramePing, n)
		}
		ctx, cancel := context.WithTimeout(context.Background(), writeTimeout)
		err := c.conn.Write(ctx, websocket.MessageBinary, frame)
		cancel()
		if err != nil {
			c.close()
			return
		}
		if len(frame) > 0 && derpproto.FrameType(frame[0]) == derpproto.FrameError {
			c.close()
			return
		}
	}
}

// enqueue queues frame without blocking. It reports false when the queue is
// full or the client has gone.
func (c *client) enqueue(frame []byte) bool {
	select {
	case <-c.done:
		return false
	default:
	}
	if c.queued.Load()+int64(len(frame)) > sendQueueBytes {
		return false
	}
	select {
	case c.send <- frame:
		c.queued.Add(int64(len(frame)))
		return true
	default:
		return false
	}
}

// peerGone tells the client that k is not here, at most peerGoneRate times
// per second (token bucket), so that sends to random keys cannot make the
// server do unbounded work.
func (c *client) peerGone(k key.Public, reason byte) {
	c.mu.Lock()
	now := time.Now()
	c.goneTokens = min(peerGoneBurst, c.goneTokens+now.Sub(c.goneLast).Seconds()*peerGoneRate)
	c.goneLast = now
	if c.goneTokens < 1 {
		c.mu.Unlock()
		return
	}
	c.goneTokens--
	c.mu.Unlock()
	c.enqueue(derpproto.EncodePeerGone(k, reason))
}

func (c *client) close() {
	c.closeOnce.Do(func() {
		close(c.done)
		go c.conn.Close(websocket.StatusNormalClosure, "")
	})
}

// RunSTUN answers STUN Binding requests on conn until ctx is done.
func (s *Server) RunSTUN(ctx context.Context, conn net.PacketConn) error {
	go func() {
		<-ctx.Done()
		conn.Close()
	}()
	buf := make([]byte, 1500)
	for {
		n, addr, err := conn.ReadFrom(buf)
		if err != nil {
			if ctx.Err() != nil || errors.Is(err, net.ErrClosed) {
				return nil
			}
			var ne net.Error
			if errors.As(err, &ne) && ne.Timeout() {
				continue
			}
			return err
		}
		if n < minSTUNRequest {
			continue
		}
		tx, err := stun.ParseRequest(buf[:n])
		if err != nil {
			continue
		}
		ua, ok := addr.(*net.UDPAddr)
		if !ok {
			continue
		}
		ap := ua.AddrPort()
		ap = netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port())
		if _, err := conn.WriteTo(stun.Response(tx, ap), addr); err == nil {
			metrics.STUNRequests.Inc()
		}
	}
}
