package control

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

// The control plane answers like apps/control-plane/internal/node/enroll.go.
func TestEnrollerExplainsEnrollmentKeyErrors(t *testing.T) {
	const key = "0123456789abcdef0123"
	cases := []struct {
		name     string
		closed   bool
		blocked  bool
		reason   string // sent with a refused key
		sendKey  string
		wantHint string
	}{
		{name: "closed server", closed: true, sendKey: key, wantHint: "administrator must set UZEK_ENROLLMENT_KEY"},
		{name: "no key", sendKey: "", wantHint: "set enrollment_key in meshd.json"},
		{name: "wrong key", sendKey: "yanlis-anahtar-0000", wantHint: "does not match"},
		{name: "used one-time key", sendKey: "UZK-1", reason: "used", wantHint: "create a new one-time key"},
		{name: "expired one-time key", sendKey: "UZK-1", reason: "expired", wantHint: "create a new one-time key"},
		{name: "deleted in the panel", blocked: true, sendKey: key, wantHint: "unblock it"},
		{name: "right key", sendKey: key},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			var gotHeader string
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				gotHeader = r.Header.Get("X-Enrollment-Key")
				w.Header().Set("Content-Type", "application/json")
				switch {
				case tc.closed:
					w.WriteHeader(http.StatusServiceUnavailable)
					_ = json.NewEncoder(w).Encode(map[string]string{"error": "node registration is closed", "code": "enrollment_closed"})
				case tc.blocked:
					w.WriteHeader(http.StatusForbidden)
					_ = json.NewEncoder(w).Encode(map[string]string{"error": "removed in the panel", "code": "node_blocked"})
				case gotHeader != key:
					w.WriteHeader(http.StatusUnauthorized)
					_ = json.NewEncoder(w).Encode(map[string]string{"error": "invalid enrollment key", "code": "enrollment_key", "reason": tc.reason})
				default:
					_ = json.NewEncoder(w).Encode(map[string]any{"node_id": "n", "access_token": "tok", "refresh_token": "r", "expires_in": 900})
				}
			}))
			defer srv.Close()

			e := &Enroller{BaseURL: srv.URL, StateDir: t.TempDir(), EnrollmentKey: tc.sendKey, Hostname: "pc"}
			tok, err := e.Token(context.Background())
			if gotHeader != tc.sendKey {
				t.Fatalf("sent X-Enrollment-Key %q, want %q", gotHeader, tc.sendKey)
			}
			if tc.wantHint == "" {
				if err != nil || tok != "tok" {
					t.Fatalf("token %q, err %v", tok, err)
				}
				return
			}
			if err == nil || !strings.Contains(err.Error(), tc.wantHint) {
				t.Fatalf("error %v, want hint %q", err, tc.wantHint)
			}
		})
	}
}
