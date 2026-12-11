package node

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
)

var testNow = time.Unix(1_800_000_000, 0)

type testKey struct {
	priv *ecdsa.PrivateKey
	pub  string
}

func newKey(t *testing.T) testKey {
	t.Helper()
	priv, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	der, err := x509.MarshalPKIXPublicKey(&priv.PublicKey)
	if err != nil {
		t.Fatal(err)
	}
	return testKey{priv: priv, pub: base64.StdEncoding.EncodeToString(der)}
}

func (k testKey) body(t *testing.T, nodeID string, ts int64) map[string]any {
	t.Helper()
	digest := sha256.Sum256(RegisterSignedMessage(nodeID, k.pub, ts))
	sig, err := ecdsa.SignASN1(rand.Reader, k.priv, digest[:])
	if err != nil {
		t.Fatal(err)
	}
	return map[string]any{
		"node_id":    nodeID,
		"public_key": k.pub,
		"hostname":   "pc",
		"timestamp":  ts,
		"signature":  base64.StdEncoding.EncodeToString(sig),
	}
}

func setup(t *testing.T, opts EnrollOptions) (*gin.Engine, *Registry, *auth.Manager) {
	t.Helper()
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	reg := NewRegistry(log)
	m := auth.NewManager(config.AuthConfig{
		JWTSecret:     "test-secret-that-is-long-enough-0123456789",
		Issuer:        "test",
		TokenExpiry:   time.Minute,
		RefreshExpiry: time.Hour,
	}, log)
	m.SetNodeExists(func(id string) bool { _, ok := reg.Get(id); return ok })
	opts.Now = func() time.Time { return testNow }
	opts.TokenTTL = time.Minute
	r := gin.New()
	r.POST("/api/v1/register", EnrollHandler(reg, m, opts, log))
	return r, reg, m
}

func post(r http.Handler, body any, headers map[string]string) (*httptest.ResponseRecorder, map[string]any) {
	var buf bytes.Buffer
	_ = json.NewEncoder(&buf).Encode(body)
	req := httptest.NewRequest(http.MethodPost, "/api/v1/register", &buf)
	req.Header.Set("Content-Type", "application/json")
	for k, v := range headers {
		req.Header.Set(k, v)
	}
	w := httptest.NewRecorder()
	r.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w, out
}

func TestSignedRegistrationAndReRegistration(t *testing.T) {
	r, _, m := setup(t, EnrollOptions{})
	k := newKey(t)
	ts := testNow.Unix()

	w, out := post(r, k.body(t, "pc-1", ts), nil)
	if w.Code != http.StatusOK {
		t.Fatalf("first register: %d %s", w.Code, w.Body)
	}
	claims, err := m.ValidateToken(out["access_token"].(string))
	if err != nil || claims.NodeID != "pc-1" || claims.Kind != auth.KindNode {
		t.Fatalf("bad token: %v %+v", err, claims)
	}
	if out["expires_in"].(float64) != 60 {
		t.Fatalf("expires_in = %v", out["expires_in"])
	}

	// The same key may register the same ID again (agent restart).
	if w, _ := post(r, k.body(t, "pc-1", ts+1), nil); w.Code != http.StatusOK {
		t.Fatalf("re-register: %d %s", w.Code, w.Body)
	}
}

func TestExistingNodeNeedsSignature(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{})
	k := newKey(t)
	if w, _ := post(r, k.body(t, "pc-1", testNow.Unix()), nil); w.Code != http.StatusOK {
		t.Fatalf("register: %d", w.Code)
	}
	// Knowing ID + public key is not enough.
	w, out := post(r, map[string]any{"node_id": "pc-1", "public_key": k.pub}, nil)
	if w.Code != http.StatusUnauthorized || out["code"] != "signature_required" {
		t.Fatalf("unsigned takeover: %d %v", w.Code, out)
	}
}

func TestUnsignedNewNode(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{})
	if w, _ := post(r, map[string]any{"node_id": "legacy", "public_key": "x"}, nil); w.Code != http.StatusOK {
		t.Fatalf("legacy unsigned new node: %d", w.Code)
	}
	r, _, _ = setup(t, EnrollOptions{RequireSignature: true})
	if w, _ := post(r, map[string]any{"node_id": "legacy", "public_key": "x"}, nil); w.Code != http.StatusUnauthorized {
		t.Fatalf("require signature: %d", w.Code)
	}
}

func TestBadSignatures(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{})
	k, other := newKey(t), newKey(t)

	// Signed by a different key.
	b := other.body(t, "pc-1", testNow.Unix())
	b["public_key"] = k.pub
	if w, out := post(r, b, nil); w.Code != http.StatusUnauthorized || out["code"] != "signature" {
		t.Fatalf("wrong key: %d %v", w.Code, out)
	}
	// Signature for another node ID.
	b = k.body(t, "pc-2", testNow.Unix())
	b["node_id"] = "pc-1"
	if w, _ := post(r, b, nil); w.Code != http.StatusUnauthorized {
		t.Fatalf("wrong id: %d", w.Code)
	}
	// Old timestamp.
	if w, out := post(r, k.body(t, "pc-1", testNow.Add(-10*time.Minute).Unix()), nil); w.Code != http.StatusUnauthorized || out["code"] != "clock_skew" {
		t.Fatalf("stale: %d %v", w.Code, out)
	}
}

func TestConflicts(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{})
	k, other := newKey(t), newKey(t)
	ts := testNow.Unix()
	if w, _ := post(r, k.body(t, "pc-1", ts), nil); w.Code != http.StatusOK {
		t.Fatal("register")
	}
	if w, out := post(r, other.body(t, "pc-1", ts), nil); w.Code != http.StatusConflict || out["code"] != "node_id_taken" {
		t.Fatalf("id taken: %d %v", w.Code, out)
	}
	if w, out := post(r, k.body(t, "pc-2", ts), nil); w.Code != http.StatusConflict || out["code"] != "public_key_taken" {
		t.Fatalf("key taken: %d %v", w.Code, out)
	}
}

func TestEnrollmentKey(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{EnrollmentKey: "s3cret"})
	k := newKey(t)
	ts := testNow.Unix()
	if w, out := post(r, k.body(t, "pc-1", ts), nil); w.Code != http.StatusUnauthorized || out["code"] != "enrollment_key" {
		t.Fatalf("missing key: %d %v", w.Code, out)
	}
	if w, _ := post(r, k.body(t, "pc-1", ts), map[string]string{"X-Enrollment-Key": "nope"}); w.Code != http.StatusUnauthorized {
		t.Fatalf("wrong key: %d", w.Code)
	}
	if w, _ := post(r, k.body(t, "pc-1", ts), map[string]string{"X-Enrollment-Key": "s3cret"}); w.Code != http.StatusOK {
		t.Fatalf("good key: %d", w.Code)
	}
}

func TestDeletedNodeCannotRefresh(t *testing.T) {
	r, reg, m := setup(t, EnrollOptions{})
	k := newKey(t)
	_, out := post(r, k.body(t, "pc-1", testNow.Unix()), nil)
	refresh := out["refresh_token"].(string)
	if _, _, err := m.RefreshToken(refresh); err != nil {
		t.Fatalf("refresh before delete: %v", err)
	}
	if err := reg.Delete("pc-1"); err != nil {
		t.Fatal(err)
	}
	if _, _, err := m.RefreshToken(refresh); err == nil {
		t.Fatal("deleted node refreshed its token")
	}
}
