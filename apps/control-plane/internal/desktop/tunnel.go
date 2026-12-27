package desktop

import (
	"bytes"
	"context"
	"errors"
	"io"
	"net"
	"net/http"
	"strconv"
	"sync"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/gorilla/websocket"
)

// Guacamole status codes, sent as the reason when the WebSocket closes.
const (
	statusSuccess          = 0
	statusServerError      = 0x0200
	statusUpstreamNotFound = 0x0207
	statusForbidden        = 0x0303
)

const (
	// The browser's side pings twice a second, but a phone stops its timers
	// while the page is in the background.
	browserTimeout = 60 * time.Second
	writeTimeout   = 15 * time.Second
	// One WebSocket message carries whole instructions, up to about this many
	// bytes when several are waiting.
	messageSize = 32 * 1024
)

var upgrader = websocket.Upgrader{
	Subprotocols:    []string{"guacamole"},
	ReadBufferSize:  4 * 1024,
	WriteBufferSize: messageSize,
	// The ticket is the authorization; the panel is on another port.
	CheckOrigin: func(*http.Request) bool { return true },
}

// tunnel serves the WebSocket of a private session.
func (s *Service) tunnel(c *gin.Context) {
	t, ok := s.takeTicket(c.Query("ticket"))
	if !ok || !s.opts.May(t.user, t.nodeID) {
		fail(c, http.StatusForbidden, "bad_ticket", "unknown, used or expired ticket")
		return
	}
	ws, err := upgrader.Upgrade(c.Writer, c.Request, nil)
	if err != nil {
		s.opts.Log.Warnw("Private session: WebSocket upgrade failed", "nodeID", t.nodeID, "error", err)
		return
	}
	defer ws.Close()

	log := s.opts.Log.With("nodeID", t.nodeID, "address", t.address, "user", t.user)
	guacd, ir, id, err := s.openGuacd(t)
	t.login = login{}
	if err != nil {
		log.Errorw("Private session: guacd connection failed", "error", err)
		status := statusServerError
		var netErr *net.OpError
		if errors.As(err, &netErr) {
			status = statusUpstreamNotFound
		}
		closeTunnel(ws, status)
		return
	}
	defer guacd.Close()
	defer s.addSession(t.nodeID, t.user, func() { guacd.Close() })()
	if !s.opts.May(t.user, t.nodeID) { // since Recheck did not see this session yet
		return
	}

	started := time.Now()
	log.Infow("Private session opened")
	err = pump(ws, guacd, ir, id)
	log.Infow("Private session closed", "duration", time.Since(started).Round(time.Second), "reason", err)
}

func (s *Service) openGuacd(t ticket) (net.Conn, *instructionReader, string, error) {
	params, err := s.connectionParams(t)
	if err != nil {
		return nil, nil, "", err
	}
	ctx, cancel := context.WithTimeout(context.Background(), handshakeTimeout)
	defer cancel()
	conn, err := s.dial(ctx, "tcp", s.opts.GuacdAddr)
	if err != nil {
		return nil, nil, "", err
	}
	conn.SetDeadline(time.Now().Add(handshakeTimeout))
	ir := newInstructionReader(conn)
	id, err := handshake(conn, ir, t.info, params)
	if err != nil {
		conn.Close()
		return nil, nil, "", err
	}
	conn.SetDeadline(time.Time{})
	return conn, ir, id, nil
}

// pump copies instructions both ways until one side closes, and returns why.
func pump(ws *websocket.Conn, guacd net.Conn, ir *instructionReader, id string) error {
	var wmu sync.Mutex // gorilla/websocket allows one writer at a time
	write := func(b []byte) error {
		wmu.Lock()
		defer wmu.Unlock()
		ws.SetWriteDeadline(time.Now().Add(writeTimeout))
		return ws.WriteMessage(websocket.TextMessage, b)
	}

	// An instruction with an empty opcode belongs to the tunnel, not to
	// guacd. The first one tells the browser that the tunnel is open.
	if err := write(encodeInstruction("", id)); err != nil {
		return err
	}

	fromGuacd := make(chan error, 1)
	go func() {
		err := guacdToBrowser(ir, write)
		status := statusSuccess
		if err != nil && !errors.Is(err, io.EOF) && !errors.Is(err, net.ErrClosed) {
			status = statusServerError
		}
		wmu.Lock()
		closeTunnel(ws, status)
		wmu.Unlock()
		ws.Close() // unblocks browserToGuacd
		fromGuacd <- err
	}()

	err := browserToGuacd(ws, guacd, write)
	// guacd ends the RDP connection when its client goes away; the Windows
	// session stays, locked.
	guacd.Close()
	if gerr := <-fromGuacd; gerr != nil && !errors.Is(gerr, net.ErrClosed) {
		return gerr // guacd stopped first; err only follows from that
	}
	return err
}

func guacdToBrowser(ir *instructionReader, write func([]byte) error) error {
	var message []byte
	for {
		raw, _, err := ir.next()
		if err != nil {
			return err
		}
		message = append(message, raw...)
		if ir.buffered() && len(message) < messageSize {
			continue
		}
		if err := write(message); err != nil {
			return err
		}
		message = message[:0]
	}
}

func browserToGuacd(ws *websocket.Conn, guacd io.Writer, write func([]byte) error) error {
	ws.SetReadLimit(256 * 1024)
	for {
		ws.SetReadDeadline(time.Now().Add(browserTimeout))
		_, message, err := ws.ReadMessage()
		if err != nil {
			return err
		}
		if bytes.HasPrefix(message, []byte("0.")) {
			// The browser measures the connection with pings; it wants them back.
			if err := write(message); err != nil {
				return err
			}
			continue
		}
		if _, err := guacd.Write(message); err != nil {
			return err
		}
	}
}

func closeTunnel(ws *websocket.Conn, status int) {
	code := websocket.CloseNormalClosure
	if status != statusSuccess {
		code = websocket.CloseInternalServerErr
	}
	ws.WriteControl(websocket.CloseMessage,
		websocket.FormatCloseMessage(code, strconv.Itoa(status)), time.Now().Add(time.Second))
}
