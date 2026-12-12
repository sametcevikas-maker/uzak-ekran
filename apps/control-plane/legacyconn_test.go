package main

import (
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

// legacyPair returns the server side of a WebSocket, wrapped like the
// /api/v1/ws handler wraps an agent, and the client (agent) side.
func legacyPair(t *testing.T) (*legacyConn, *websocket.Conn) {
	t.Helper()
	serverSide := make(chan *websocket.Conn, 1)
	upgrader := websocket.Upgrader{CheckOrigin: func(*http.Request) bool { return true }}
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		c, err := upgrader.Upgrade(w, r, nil)
		if err != nil {
			t.Errorf("upgrade: %v", err)
			return
		}
		serverSide <- c
	}))
	t.Cleanup(srv.Close)

	client, _, err := websocket.DefaultDialer.Dial("ws"+strings.TrimPrefix(srv.URL, "http"), nil)
	if err != nil {
		t.Fatalf("dial: %v", err)
	}
	t.Cleanup(func() { client.Close() })

	select {
	case c := <-serverSide:
		lc := newLegacyConn(c)
		t.Cleanup(func() { lc.Close() })
		return lc, client
	case <-time.After(5 * time.Second):
		t.Fatal("server side of the WebSocket never arrived")
		return nil, nil
	}
}

// A panel's offer and ICE candidates, the agent's own pong/ack and the
// keep-alive ping reach one agent connection at the same time. Unserialised,
// gorilla/websocket panics ("concurrent write to websocket connection"),
// which took the whole control plane down.
func TestLegacyConnConcurrentWrites(t *testing.T) {
	conn, client := legacyPair(t)

	const writers, perWriter = 16, 200
	received := make(chan map[string]bool, 1)
	go func() {
		seen := make(map[string]bool, writers*perWriter)
		for len(seen) < writers*perWriter {
			_, msg, err := client.ReadMessage()
			if err != nil {
				t.Errorf("read after %d messages: %v", len(seen), err)
				break
			}
			seen[string(msg)] = true
		}
		received <- seen
	}()

	var wg sync.WaitGroup
	for w := 0; w < writers; w++ {
		wg.Add(1)
		go func(w int) {
			defer wg.Done()
			for i := 0; i < perWriter; i++ {
				msg := fmt.Sprintf(`{"type":"ice-candidate","writer":%d,"seq":%d}`, w, i)
				if err := conn.WriteMessage(websocket.TextMessage, []byte(msg)); err != nil {
					t.Errorf("writer %d message %d: %v", w, i, err)
					return
				}
				if i%50 == 0 {
					// WriteControl may run alongside WriteMessage (gorilla's rule).
					_ = conn.WriteControl(websocket.PingMessage, nil, time.Now().Add(time.Second))
				}
			}
		}(w)
	}
	wg.Wait()

	select {
	case seen := <-received:
		if len(seen) != writers*perWriter {
			t.Fatalf("agent received %d distinct messages, want %d", len(seen), writers*perWriter)
		}
	case <-time.After(10 * time.Second):
		t.Fatal("agent did not receive all messages")
	}
}

// An agent that stops reading must not block the panel's signaling forever.
func TestLegacyConnWriteTimeout(t *testing.T) {
	conn, _ := legacyPair(t) // the client never reads
	conn.writeTimeout = 200 * time.Millisecond

	payload := make([]byte, 1<<20)
	done := make(chan error, 1)
	go func() {
		// Fill the socket buffers; a write then has to wait for the reader.
		for i := 0; i < 512; i++ {
			if err := conn.WriteMessage(websocket.BinaryMessage, payload); err != nil {
				done <- err
				return
			}
		}
		done <- nil
	}()

	select {
	case err := <-done:
		if err == nil {
			t.Fatal("512 MiB written to an agent that never reads; expected a write timeout")
		}
	case <-time.After(30 * time.Second):
		t.Fatal("WriteMessage blocked past its write timeout")
	}
}
