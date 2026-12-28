package ice

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
)

const secret = "0123456789abcdef0123456789abcdef"

func TestServersSignsLikeCoturn(t *testing.T) {
	cfg := config.ICEConfig{
		STUNURLs:   []string{"stun:panel.example.com:3478"},
		TURNURLs:   []string{"turn:panel.example.com:3478?transport=udp", "turn:panel.example.com:3478?transport=tcp"},
		TURNSecret: secret,
	}
	got := Servers(cfg, "user-1", time.Unix(1_800_000_000, 0))
	if len(got) != 2 || got[0].Username != "" || len(got[1].URLs) != 2 {
		t.Fatalf("servers: %+v", got)
	}
	// printf '1800043200:user-1' | openssl dgst -sha1 -hmac "$secret" -binary | base64
	if got[1].Username != "1800043200:user-1" || got[1].Credential != "DVK6+osCoOAi4ZpB7JXtr83hOI8=" {
		t.Errorf("credentials: %q %q", got[1].Username, got[1].Credential)
	}
}

func TestServersWithoutRelay(t *testing.T) {
	got := Servers(config.ICEConfig{STUNURLs: []string{"stun:a:1"}}, "user-1", time.Now())
	if len(got) != 1 || got[0].Credential != "" {
		t.Errorf("servers: %+v", got)
	}
}

func TestRouteIsForPanelUsers(t *testing.T) {
	gin.SetMode(gin.TestMode)
	manager := auth.NewManager(config.AuthConfig{JWTSecret: secret, TokenExpiry: time.Hour, RefreshExpiry: time.Hour}, nil)
	router := gin.New()
	users := router.Group("/api/v1")
	users.Use(manager.GinMiddleware(), auth.RequireKind(auth.KindUser))
	RegisterRoutes(users, config.ICEConfig{TURNURLs: []string{"turn:a:1"}, TURNSecret: secret})

	ask := func(token string) *httptest.ResponseRecorder {
		req := httptest.NewRequest(http.MethodGet, "/api/v1/ice-servers", nil)
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		w := httptest.NewRecorder()
		router.ServeHTTP(w, req)
		return w
	}
	if w := ask(""); w.Code != http.StatusUnauthorized {
		t.Errorf("without a token: %d", w.Code)
	}
	node, _, err := manager.GenerateToken("node-1", "")
	if err != nil {
		t.Fatal(err)
	}
	if w := ask(node); w.Code != http.StatusForbidden {
		t.Errorf("an agent: %d", w.Code)
	}
	user, err := manager.GenerateUserToken(&auth.User{ID: "user-1"})
	if err != nil {
		t.Fatal(err)
	}
	w := ask(user.AccessToken)
	var body struct {
		ICEServers []Server `json:"iceServers"`
		ExpiresIn  int      `json:"expiresIn"`
	}
	if err := json.Unmarshal(w.Body.Bytes(), &body); err != nil || w.Code != http.StatusOK {
		t.Fatalf("%d %s: %v", w.Code, w.Body, err)
	}
	if len(body.ICEServers) != 1 || body.ICEServers[0].Credential == "" || body.ExpiresIn != 12*3600 {
		t.Errorf("body: %s", w.Body)
	}
}
