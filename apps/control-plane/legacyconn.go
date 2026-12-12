package main

import (
	"sync"
	"time"

	"github.com/gorilla/websocket"
)

// legacyWriteTimeout bounds one write to an agent's legacy WebSocket, so an
// agent that stops reading cannot block the goroutines that signal to it.
const legacyWriteTimeout = 10 * time.Second

// legacyConn is an agent's legacy /api/v1/ws connection.
//
// gorilla/websocket allows only one writer at a time (WriteControl and Close
// excepted) and panics with "concurrent write to websocket connection"
// otherwise. Signaling for one agent is written from several goroutines: the
// agent's own read loop (pong, ack), Socket.IO handlers of every panel that
// talks to it (offer, ICE candidates, peer-connected) and the read loops of
// other agents. Every WriteMessage therefore takes wmu.
type legacyConn struct {
	*websocket.Conn
	wmu          sync.Mutex
	writeTimeout time.Duration
}

func newLegacyConn(c *websocket.Conn) *legacyConn {
	return &legacyConn{Conn: c, writeTimeout: legacyWriteTimeout}
}

// WriteMessage sends one message; safe for concurrent use. After a timeout
// the connection is unusable (gorilla/websocket) and the agent reconnects.
func (c *legacyConn) WriteMessage(messageType int, data []byte) error {
	c.wmu.Lock()
	defer c.wmu.Unlock()
	if c.writeTimeout > 0 {
		if err := c.Conn.SetWriteDeadline(time.Now().Add(c.writeTimeout)); err != nil {
			return err
		}
	}
	return c.Conn.WriteMessage(messageType, data)
}
