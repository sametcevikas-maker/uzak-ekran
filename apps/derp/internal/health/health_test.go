package health

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"go.uber.org/zap"

	"uzek.local/derp/derpclient"
	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/key"
)

func TestHealthEndpoint(t *testing.T) {
	// Create server
	srv := derpserver.NewServer(derpserver.Config{RegionID: 1, RegionCode: "test"})
	handler := NewHandler(srv, zap.NewNop().Sugar())

	// Test with no clients
	req := httptest.NewRequest(http.MethodGet, "/health", nil)
	w := httptest.NewRecorder()
	handler.ServeHTTP(w, req)

	if w.Code != http.StatusOK {
		t.Fatalf("status = %d, want %d", w.Code, http.StatusOK)
	}
	if w.Header().Get("Content-Type") != "application/json" {
		t.Fatalf("Content-Type = %q, want %q", w.Header().Get("Content-Type"), "application/json")
	}

	var resp map[string]any
	if err := json.NewDecoder(w.Body).Decode(&resp); err != nil {
		t.Fatalf("decode failed: %v", err)
	}
	if resp["status"] != "ok" {
		t.Fatalf("status = %v, want 'ok'", resp["status"])
	}
	if resp["clients"] != float64(0) {
		t.Fatalf("clients = %v, want 0", resp["clients"])
	}
	wantKey := srv.PublicKey().String()
	if resp["public_key"] != wantKey {
		t.Fatalf("public_key = %v, want %v", resp["public_key"], wantKey)
	}
}

func TestHealthEndpointWithClient(t *testing.T) {
	// Create server and handler
	srv := derpserver.NewServer(derpserver.Config{RegionID: 1, RegionCode: "test"})
	handler := NewHandler(srv, zap.NewNop().Sugar())

	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, srv)
	hs := httptest.NewServer(mux)
	defer hs.Close()
	wsURL := "ws" + hs.URL[4:] + derpproto.Path

	// Connect a client
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	priv := key.NewPrivate()
	c, err := derpclient.Dial(ctx, wsURL, priv, derpclient.Options{})
	if err != nil {
		t.Fatalf("Dial failed: %v", err)
	}
	t.Cleanup(func() { c.Close() })

	// Wait for client to be registered (up to 5s)
	deadline := time.Now().Add(5 * time.Second)
	for srv.ClientCount() != 1 {
		if time.Now().After(deadline) {
			t.Fatalf("client count = %d, want 1", srv.ClientCount())
		}
		time.Sleep(10 * time.Millisecond)
	}

	// Test health endpoint with 1 client
	req := httptest.NewRequest(http.MethodGet, "/health", nil)
	w := httptest.NewRecorder()
	handler.ServeHTTP(w, req)

	if w.Code != http.StatusOK {
		t.Fatalf("status = %d, want %d", w.Code, http.StatusOK)
	}

	var resp map[string]any
	if err := json.NewDecoder(w.Body).Decode(&resp); err != nil {
		t.Fatalf("decode failed: %v", err)
	}
	if resp["status"] != "ok" {
		t.Fatalf("status = %v, want 'ok'", resp["status"])
	}
	if resp["clients"] != float64(1) {
		t.Fatalf("clients = %v, want 1", resp["clients"])
	}

	// Close client
	if err := c.Close(); err != nil {
		t.Fatalf("Close failed: %v", err)
	}

	// Wait for client count to go back to 0 (up to 5s)
	deadline = time.Now().Add(5 * time.Second)
	for srv.ClientCount() != 0 {
		if time.Now().After(deadline) {
			t.Fatalf("client count = %d, want 0 after close", srv.ClientCount())
		}
		time.Sleep(10 * time.Millisecond)
	}

	// Verify health endpoint shows 0 clients
	req = httptest.NewRequest(http.MethodGet, "/health", nil)
	w = httptest.NewRecorder()
	handler.ServeHTTP(w, req)

	if err := json.NewDecoder(w.Body).Decode(&resp); err != nil {
		t.Fatalf("decode failed: %v", err)
	}
	if resp["clients"] != float64(0) {
		t.Fatalf("clients = %v, want 0 after close", resp["clients"])
	}
}
