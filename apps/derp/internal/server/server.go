package server

import (
	"context"
	"encoding/binary"
	"fmt"
	"net"
	"net/http"
	"sync"
	"time"

	"go.uber.org/zap"
)

type Config struct {
	RegionID   int
	RegionCode string
	RegionName string
	STUNAddr   string
	Logger     *zap.SugaredLogger
}

type Server struct {
	config Config
	clients map[string]*Client
	mu      sync.RWMutex
}

type Client struct {
	id        string
	conn      net.Conn
	regionID  int
	lastSeen  time.Time
}

func NewServer(cfg Config) *Server {
	return &Server{
		config:  cfg,
		clients: make(map[string]*Client),
	}
}

func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	// Handle DERP HTTP/2 connections
	if r.Header.Get("Upgrade") == "derp" {
		s.handleUpgrade(w, r)
		return
	}

	http.Error(w, "DERP server", http.StatusOK)
}

func (s *Server) handleUpgrade(w http.ResponseWriter, r *http.Request) {
	hijacker, ok := w.(http.Hijacker)
	if !ok {
		http.Error(w, "WebSocket upgrade required", http.StatusInternalServerError)
		return
	}

	conn, _, err := hijacker.Hijack()
	if err != nil {
		s.config.Logger.Errorw("Failed to hijack connection", "error", err)
		return
	}

	clientID := fmt.Sprintf("client-%d", time.Now().UnixNano())
	client := &Client{
		id:       clientID,
		conn:     conn,
		regionID: s.config.RegionID,
		lastSeen: time.Now(),
	}

	s.mu.Lock()
	s.clients[clientID] = client
	s.mu.Unlock()

	s.config.Logger.Infow("Client connected", "client_id", clientID, "total", len(s.clients))

	go s.handleClient(client)
}

func (s *Server) handleClient(client *Client) {
	defer func() {
		client.conn.Close()
		s.mu.Lock()
		delete(s.clients, client.id)
		s.mu.Unlock()
		s.config.Logger.Infow("Client disconnected", "client_id", client.id, "total", len(s.clients))
	}()

	buffer := make([]byte, 4096)
	for {
		client.conn.SetReadDeadline(time.Now().Add(60 * time.Second))
		n, err := client.conn.Read(buffer)
		if err != nil {
			if err != context.DeadlineExceeded {
				s.config.Logger.Debugw("Client read error", "client_id", client.id, "error", err)
			}
			return
		}

		client.lastSeen = time.Now()
		s.handleMessage(client, buffer[:n])
	}
}

func (s *Server) handleMessage(client *Client, data []byte) {
	if len(data) < 4 {
		return
	}

	msgType := binary.BigEndian.Uint32(data[:4])
	payload := data[4:]

	switch msgType {
	case 1: // Ping
		s.sendPong(client)
	case 2: // Connect request
		s.handleConnect(client, payload)
	case 3: // Data relay
		s.handleRelay(client, payload)
	default:
		s.config.Logger.Debugw("Unknown message type", "type", msgType)
	}
}

func (s *Server) sendPong(client *Client) {
	pong := make([]byte, 4)
	binary.BigEndian.PutUint32(pong, 2) // Pong type
	client.conn.Write(pong)
}

func (s *Server) handleConnect(client *Client, payload []byte) {
	// Parse connect request
	s.config.Logger.Debugw("Connect request", "client_id", client.id)
}

func (s *Server) handleRelay(client *Client, payload []byte) {
	// Relay data to target client
	if len(payload) < 8 {
		return
	}

	targetID := string(payload[:8])
	message := payload[8:]

	s.mu.RLock()
	target, ok := s.clients[targetID]
	s.mu.RUnlock()

	if ok {
		data := make([]byte, 4+len(message))
		binary.BigEndian.PutUint32(data, 3) // Data message
		copy(data[4:], message)
		target.conn.Write(data)
	}
}

func (s *Server) RunSTUN(ctx context.Context, conn net.PacketConn) error {
	buffer := make([]byte, 1500)
	for {
		select {
		case <-ctx.Done():
			return ctx.Err()
		default:
			conn.SetReadDeadline(time.Now().Add(time.Second))
			n, addr, err := conn.ReadFrom(buffer)
			if err != nil {
				if err != context.DeadlineExceeded {
					continue
				}
			}
			if n > 0 {
				// Simple STUN binding response
				response := make([]byte, n)
				copy(response, buffer[:n])
				conn.WriteTo(response, addr)
			}
		}
	}
}

type HTTPHandler struct {
	server *Server
}

func NewHTTPHandler(s *Server) *HTTPHandler {
	return &HTTPHandler{server: s}
}

func (h *HTTPHandler) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	h.server.ServeHTTP(w, r)
}