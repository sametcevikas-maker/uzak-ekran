package auth

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/golang-jwt/jwt/v5"
	"go.uber.org/zap"
	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"
	"uzek.local/control-plane/internal/config"
)

const testSecret = "0123456789abcdef0123456789abcdef-test"

func newTestManager(t *testing.T) *Manager {
	t.Helper()
	return NewManager(config.AuthConfig{
		JWTSecret:     testSecret,
		Issuer:        "test-issuer",
		TokenExpiry:   time.Minute,
		RefreshExpiry: time.Hour,
	}, zap.NewNop().Sugar())
}

func TestNodeTokenRoundTrip(t *testing.T) {
	m := newTestManager(t)
	access, refresh, err := m.GenerateToken("node-1", "")
	if err != nil {
		t.Fatal(err)
	}
	c, err := m.ValidateToken(access)
	if err != nil || c.Kind != KindNode || c.NodeID != "node-1" {
		t.Fatalf("access token: claims=%+v err=%v", c, err)
	}
	if _, err := m.ValidateToken(refresh); err == nil {
		t.Fatal("refresh token must not be accepted as an access token")
	}
	if _, err := m.ValidateRefreshToken(access); err == nil {
		t.Fatal("access token must not be accepted as a refresh token")
	}
	if _, _, err := m.RefreshToken(refresh); err != nil {
		t.Fatalf("refresh: %v", err)
	}
}

func TestRejectsForgedAndForeignTokens(t *testing.T) {
	m := newTestManager(t)
	now := time.Now()
	base := Claims{
		RegisteredClaims: jwt.RegisteredClaims{Subject: "u1", Issuer: "test-issuer", IssuedAt: jwt.NewNumericDate(now), ExpiresAt: jwt.NewNumericDate(now.Add(time.Minute))},
		Type:             TypeAccess, Kind: KindUser,
	}
	sign := func(c Claims, key string, method jwt.SigningMethod) string {
		s, err := jwt.NewWithClaims(method, c).SignedString([]byte(key))
		if err != nil {
			t.Fatal(err)
		}
		return s
	}

	cases := map[string]string{
		"wrong secret": sign(base, "another-secret-another-secret-123", jwt.SigningMethodHS256),
		"wrong alg":    sign(base, testSecret, jwt.SigningMethodHS512),
		"wrong issuer": func() string { c := base; c.Issuer = "evil"; return sign(c, testSecret, jwt.SigningMethodHS256) }(),
		"no kind":      func() string { c := base; c.Kind = ""; return sign(c, testSecret, jwt.SigningMethodHS256) }(),
		"no expiry":    func() string { c := base; c.ExpiresAt = nil; return sign(c, testSecret, jwt.SigningMethodHS256) }(),
		"demo-token":   "demo-token",
	}
	for name, tok := range cases {
		if _, err := m.ValidateToken(tok); err == nil {
			t.Errorf("%s: expected rejection", name)
		}
	}

	expired := base
	expired.ExpiresAt = jwt.NewNumericDate(now.Add(-time.Hour))
	if _, err := m.ValidateToken(sign(expired, testSecret, jwt.SigningMethodHS256)); err != ErrTokenExpired {
		t.Errorf("expired: got %v, want ErrTokenExpired", err)
	}
	if _, err := m.ValidateToken(sign(base, testSecret, jwt.SigningMethodHS256)); err != nil {
		t.Errorf("valid token rejected: %v", err)
	}
}

func TestPlaceholderSecretIsReplaced(t *testing.T) {
	m := NewManager(config.AuthConfig{JWTSecret: "change-me-in-production", TokenExpiry: time.Minute, RefreshExpiry: time.Hour}, zap.NewNop().Sugar())
	if string(m.secret) == "change-me-in-production" || len(m.secret) < minSecretLen {
		t.Fatal("placeholder secret must be replaced by a random one")
	}
}

func newTestStore(t *testing.T) *UserStore {
	t.Helper()
	hash, err := HashPassword("correct horse battery")
	if err != nil {
		t.Fatal(err)
	}
	s, err := NewUserStore([]config.UserConfig{{Email: "Admin@Example.com", Name: "Admin", PasswordHash: hash}}, "", "", zap.NewNop().Sugar())
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestUserStore(t *testing.T) {
	s := newTestStore(t)
	if _, err := s.Authenticate("admin@example.com", "correct horse battery"); err != nil {
		t.Fatalf("valid login failed: %v", err)
	}
	if _, err := s.Authenticate("admin@example.com", "wrong"); err == nil {
		t.Fatal("wrong password accepted")
	}
	if _, err := s.Authenticate("nobody@example.com", "correct horse battery"); err == nil {
		t.Fatal("unknown user accepted")
	}
	if _, err := NewUserStore([]config.UserConfig{{Email: "a@b.c", PasswordHash: "plaintext"}}, "", "", zap.NewNop().Sugar()); err == nil {
		t.Fatal("non-bcrypt password_hash must be rejected")
	}
}

func setupRouter(t *testing.T) (*gin.Engine, *Manager) {
	gin.SetMode(gin.TestMode)
	m := newTestManager(t)
	r := gin.New()
	g := r.Group("/api/v1")
	RegisterUserRoutes(g, m, newTestStore(t), SignInOptions{Log: zap.NewNop().Sugar()})
	admin := r.Group("/api/v1", m.GinMiddleware(), RequireKind(KindUser))
	admin.GET("/nodes", func(c *gin.Context) { c.Status(http.StatusOK) })
	return r, m
}

func do(r http.Handler, method, path, token string, body any) *httptest.ResponseRecorder {
	var buf bytes.Buffer
	if body != nil {
		_ = json.NewEncoder(&buf).Encode(body)
	}
	req := httptest.NewRequest(method, path, &buf)
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	w := httptest.NewRecorder()
	r.ServeHTTP(w, req)
	return w
}

func TestLoginFlow(t *testing.T) {
	r, m := setupRouter(t)

	w := do(r, "POST", "/api/v1/auth/login", "", map[string]string{"email": "admin@example.com", "password": "correct horse battery"})
	if w.Code != http.StatusOK {
		t.Fatalf("login: %d %s", w.Code, w.Body)
	}
	var resp struct {
		AccessToken  string `json:"access_token"`
		RefreshToken string `json:"refresh_token"`
		User         User   `json:"user"`
	}
	_ = json.Unmarshal(w.Body.Bytes(), &resp)
	if resp.AccessToken == "" || resp.User.Email != "admin@example.com" {
		t.Fatalf("bad login response: %s", w.Body)
	}
	if strings.Contains(w.Body.String(), "$2a$") {
		t.Fatal("password hash leaked in response")
	}

	if w := do(r, "GET", "/api/v1/auth/me", resp.AccessToken, nil); w.Code != http.StatusOK {
		t.Fatalf("me: %d", w.Code)
	}
	if w := do(r, "GET", "/api/v1/nodes", resp.AccessToken, nil); w.Code != http.StatusOK {
		t.Fatalf("user on admin route: %d", w.Code)
	}
	if w := do(r, "GET", "/api/v1/nodes", "demo-token", nil); w.Code != http.StatusUnauthorized {
		t.Fatalf("demo-token on admin route: %d", w.Code)
	}
	if w := do(r, "GET", "/api/v1/nodes", resp.RefreshToken, nil); w.Code != http.StatusUnauthorized {
		t.Fatalf("refresh token on admin route: %d", w.Code)
	}
	nodeAccess, _, _ := m.GenerateToken("node-1", "")
	if w := do(r, "GET", "/api/v1/nodes", nodeAccess, nil); w.Code != http.StatusForbidden {
		t.Fatalf("node token on admin route: %d", w.Code)
	}

	if w := do(r, "POST", "/api/v1/auth/refresh", "", map[string]string{"refresh_token": resp.RefreshToken}); w.Code != http.StatusOK {
		t.Fatalf("refresh: %d %s", w.Code, w.Body)
	}
	if w := do(r, "POST", "/api/v1/auth/refresh", "", map[string]string{"refresh_token": resp.AccessToken}); w.Code != http.StatusUnauthorized {
		t.Fatalf("refresh with access token: %d", w.Code)
	}
}

func TestLoginAddressLimit(t *testing.T) {
	r, _ := setupRouter(t)
	try := func(address, email string) int {
		w := httptest.NewRecorder()
		req := httptest.NewRequest("POST", "/api/v1/auth/login", strings.NewReader(`{"email":"`+email+`","password":"x"}`))
		req.Header.Set("Content-Type", "application/json")
		req.RemoteAddr = address
		r.ServeHTTP(w, req)
		return w.Code
	}
	if code := try("[2001:db8::1]:1000", strings.Repeat("a", 300)+"@example.com"); code != http.StatusUnauthorized {
		t.Errorf("an endless email: %d", code)
	}
	for i := range maxSignInsPerAddress {
		if code := try(fmt.Sprintf("[2001:db8::%x]:1000", i+1), fmt.Sprintf("u%d@example.com", i)); code != http.StatusUnauthorized {
			t.Fatalf("try %d: %d", i, code)
		}
	}
	if code := try("[2001:db8::ffff]:1000", "another@example.com"); code != http.StatusTooManyRequests {
		t.Errorf("one more email from the same network: %d", code)
	}
	if code := try("[2001:db8:1::1]:1000", "another@example.com"); code != http.StatusUnauthorized {
		t.Errorf("another network: %d", code)
	}
}

func TestLoginRateLimit(t *testing.T) {
	r, _ := setupRouter(t)
	for i := 0; i < 5; i++ {
		if w := do(r, "POST", "/api/v1/auth/login", "", map[string]string{"email": "admin@example.com", "password": "nope"}); w.Code != http.StatusUnauthorized {
			t.Fatalf("attempt %d: %d", i, w.Code)
		}
	}
	w := do(r, "POST", "/api/v1/auth/login", "", map[string]string{"email": "admin@example.com", "password": "correct horse battery"})
	if w.Code != http.StatusTooManyRequests {
		t.Fatalf("expected 429 after 5 failures, got %d", w.Code)
	}
}

func TestGRPCInterceptor(t *testing.T) {
	m := newTestManager(t)
	ic := m.UnaryInterceptor()
	ok := func(ctx context.Context, req any) (any, error) { return "ok", nil }
	call := func(method, token string) error {
		ctx := context.Background()
		if token != "" {
			ctx = metadata.NewIncomingContext(ctx, metadata.Pairs("authorization", "Bearer "+token))
		}
		_, err := ic(ctx, nil, &grpc.UnaryServerInfo{FullMethod: method}, ok)
		return err
	}
	if err := call("/grpc.health.v1.Health/Check", ""); err != nil {
		t.Fatalf("health must be public: %v", err)
	}
	if err := call("/uzek.Control/Register", ""); status.Code(err) != codes.Unauthenticated {
		t.Fatalf("missing token: %v", err)
	}
	if err := call("/uzek.Control/Register", "demo-token"); status.Code(err) != codes.Unauthenticated {
		t.Fatalf("bad token: %v", err)
	}
	tok, _, _ := m.GenerateToken("node-1", "")
	if err := call("/uzek.Control/Register", tok); err != nil {
		t.Fatalf("valid token: %v", err)
	}
}
