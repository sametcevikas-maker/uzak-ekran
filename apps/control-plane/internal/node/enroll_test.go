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
	m.SetNodeKey(reg.KeyID)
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
	r, _, m := setup(t, EnrollOptions{AllowOpen: true})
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
	r, _, _ := setup(t, EnrollOptions{AllowOpen: true})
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
	r, _, _ := setup(t, EnrollOptions{AllowOpen: true})
	if w, _ := post(r, map[string]any{"node_id": "legacy", "public_key": "x"}, nil); w.Code != http.StatusOK {
		t.Fatalf("legacy unsigned new node: %d", w.Code)
	}
	r, _, _ = setup(t, EnrollOptions{AllowOpen: true, RequireSignature: true})
	if w, _ := post(r, map[string]any{"node_id": "legacy", "public_key": "x"}, nil); w.Code != http.StatusUnauthorized {
		t.Fatalf("require signature: %d", w.Code)
	}
}

func TestBadSignatures(t *testing.T) {
	r, _, _ := setup(t, EnrollOptions{AllowOpen: true})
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
	r, _, _ := setup(t, EnrollOptions{AllowOpen: true})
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
	const key = "s3cret-enrollment-key"
	cases := []struct {
		name     string
		opts     EnrollOptions
		header   string // X-Enrollment-Key
		jsonKey  string // enrollment_key in the body
		wantCode int
		wantErr  string // "code" in the answer
		wantMsg  string
	}{
		// No key on the server: closed, whatever the agent sends.
		{name: "closed, no key", opts: EnrollOptions{}, wantCode: http.StatusServiceUnavailable, wantErr: "enrollment_closed", wantMsg: msgEnrollmentClosed},
		{name: "closed, any key", opts: EnrollOptions{}, header: "guess", wantCode: http.StatusServiceUnavailable, wantErr: "enrollment_closed"},
		{name: "closed, signature required too", opts: EnrollOptions{RequireSignature: true}, wantCode: http.StatusServiceUnavailable, wantErr: "enrollment_closed"},
		// Development mode.
		{name: "open, no key", opts: EnrollOptions{AllowOpen: true}, wantCode: http.StatusOK},
		{name: "open, stray key ignored", opts: EnrollOptions{AllowOpen: true}, header: "anything", wantCode: http.StatusOK},
		// A configured key always wins over open mode.
		{name: "key, missing", opts: EnrollOptions{EnrollmentKey: key}, wantCode: http.StatusUnauthorized, wantErr: "enrollment_key", wantMsg: msgEnrollmentKeyRequired},
		{name: "key, wrong", opts: EnrollOptions{EnrollmentKey: key}, header: "nope", wantCode: http.StatusUnauthorized, wantErr: "enrollment_key", wantMsg: msgEnrollmentKeyInvalid},
		{name: "key, prefix only", opts: EnrollOptions{EnrollmentKey: key}, header: key[:6], wantCode: http.StatusUnauthorized, wantErr: "enrollment_key"},
		{name: "key, open mode does not bypass", opts: EnrollOptions{EnrollmentKey: key, AllowOpen: true}, wantCode: http.StatusUnauthorized, wantErr: "enrollment_key"},
		{name: "key, header", opts: EnrollOptions{EnrollmentKey: key}, header: key, wantCode: http.StatusOK},
		{name: "key, JSON field", opts: EnrollOptions{EnrollmentKey: key}, jsonKey: key, wantCode: http.StatusOK},
		{name: "key, header wins over JSON", opts: EnrollOptions{EnrollmentKey: key}, header: "nope", jsonKey: key, wantCode: http.StatusUnauthorized, wantErr: "enrollment_key"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			r, reg, _ := setup(t, tc.opts)
			body := newKey(t).body(t, "pc-1", testNow.Unix())
			if tc.jsonKey != "" {
				body["enrollment_key"] = tc.jsonKey
			}
			var hdr map[string]string
			if tc.header != "" {
				hdr = map[string]string{"X-Enrollment-Key": tc.header}
			}
			w, out := post(r, body, hdr)
			if w.Code != tc.wantCode {
				t.Fatalf("status %d, want %d (%v)", w.Code, tc.wantCode, out)
			}
			if tc.wantErr != "" && out["code"] != tc.wantErr {
				t.Fatalf("code %v, want %s", out["code"], tc.wantErr)
			}
			if tc.wantMsg != "" && out["error"] != tc.wantMsg {
				t.Fatalf("error %q, want %q", out["error"], tc.wantMsg)
			}
			_, registered := reg.Get("pc-1")
			if registered != (tc.wantCode == http.StatusOK) {
				t.Fatalf("registered = %v after %d", registered, w.Code)
			}
		})
	}
}

// A closed server must not let a known node re-register either (for
// example after a restart that dropped the key from the environment, without
// storage). With storage the mode is one_time instead and known nodes go on.
func TestClosedRegistrationRefusesKnownNode(t *testing.T) {
	k := newKey(t)
	r, reg, _ := setup(t, EnrollOptions{AllowOpen: true})
	if w, _ := post(r, k.body(t, "pc-1", testNow.Unix()), nil); w.Code != http.StatusOK {
		t.Fatalf("first registration: %d", w.Code)
	}
	closed := gin.New()
	closed.POST("/api/v1/register", EnrollHandler(reg, auth.NewManager(config.AuthConfig{
		JWTSecret: "test-secret-that-is-long-enough-0123456789", Issuer: "test",
		TokenExpiry: time.Minute, RefreshExpiry: time.Hour,
	}, zap.NewNop().Sugar()), EnrollOptions{Now: func() time.Time { return testNow }}, zap.NewNop().Sugar()))
	if w, out := post(closed, k.body(t, "pc-1", testNow.Unix()), nil); w.Code != http.StatusServiceUnavailable || out["code"] != "enrollment_closed" {
		t.Fatalf("re-registration on a closed server: %d %v", w.Code, out)
	}
}

func TestDeletedNodeCannotRefresh(t *testing.T) {
	r, reg, m := setup(t, EnrollOptions{AllowOpen: true})
	k := newKey(t)
	_, out := post(r, k.body(t, "pc-1", testNow.Unix()), nil)
	refresh := out["refresh_token"].(string)
	if _, _, err := m.RefreshToken(refresh); err != nil {
		t.Fatalf("refresh before delete: %v", err)
	}
	if err := reg.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	if _, _, err := m.RefreshToken(refresh); err == nil {
		t.Fatal("deleted node refreshed its token")
	}
}

// A registered node that signs needs no key: after a rotation or a used-up
// one-time key, what its appsettings.json still holds is outdated.
func TestKnownSignedNodeNeedsNoKey(t *testing.T) {
	const key = "s3cret-enrollment-key"
	r, _, _ := setup(t, EnrollOptions{EnrollmentKey: key})
	k, ts := newKey(t), testNow.Unix()
	if w, _ := post(r, k.body(t, "pc-1", ts), map[string]string{"X-Enrollment-Key": key}); w.Code != http.StatusOK {
		t.Fatalf("first registration: %d", w.Code)
	}
	for _, hdr := range []map[string]string{nil, {"X-Enrollment-Key": "an-old-shared-key"}} {
		if w, out := post(r, k.body(t, "pc-1", ts), hdr); w.Code != http.StatusOK {
			t.Fatalf("known node with key %v: %d %v", hdr, w.Code, out)
		}
	}
	// Unsigned, or as another identity, the key still decides.
	if w, out := post(r, map[string]any{"node_id": "pc-1", "public_key": k.pub}, nil); w.Code != http.StatusUnauthorized || out["code"] != "enrollment_key" {
		t.Fatalf("unsigned: %d %v", w.Code, out)
	}
	if w, out := post(r, newKey(t).body(t, "pc-1", ts), nil); w.Code != http.StatusUnauthorized || out["code"] != "enrollment_key" {
		t.Fatalf("other key pair: %d %v", w.Code, out)
	}
	if w, out := post(r, k.body(t, "pc-2", ts), nil); w.Code != http.StatusUnauthorized || out["code"] != "enrollment_key" {
		t.Fatalf("other node ID: %d %v", w.Code, out)
	}
	// A wrong clock is reported as such, not as a key problem.
	if w, out := post(r, k.body(t, "pc-1", testNow.Add(-time.Hour).Unix()), nil); w.Code != http.StatusUnauthorized || out["code"] != "clock_skew" {
		t.Fatalf("known node with a wrong clock: %d %v", w.Code, out)
	}
}

func TestDeletedNodeIsBlocked(t *testing.T) {
	const key = "s3cret-enrollment-key"
	r, reg, _ := setup(t, EnrollOptions{EnrollmentKey: key})
	k, ts, hdr := newKey(t), testNow.Unix(), map[string]string{"X-Enrollment-Key": key}
	post(r, k.body(t, "pc-1", ts), hdr)
	if err := reg.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	for name, body := range map[string]map[string]any{
		"same ID":  k.body(t, "pc-1", ts),
		"new ID":   k.body(t, "pc-2", ts),
		"unsigned": {"node_id": "pc-1", "public_key": k.pub},
	} {
		if w, out := post(r, body, hdr); w.Code != http.StatusForbidden || out["code"] != "node_blocked" {
			t.Fatalf("%s: %d %v", name, w.Code, out)
		}
	}
	// The owner learns the reason even if its key is wrong by now; a stranger
	// without the key pair does not.
	if w, out := post(r, k.body(t, "pc-1", ts), nil); out["code"] != "node_blocked" {
		t.Fatalf("signed, no key: %d %v", w.Code, out)
	}
	if w, out := post(r, map[string]any{"node_id": "pc-1", "public_key": k.pub}, nil); out["code"] != "enrollment_key" {
		t.Fatalf("unsigned, no key: %d %v", w.Code, out)
	}
	if err := reg.Unblock(BlockID(k.pub), "admin@x"); err != nil {
		t.Fatal(err)
	}
	// Unblocked, it is a known node again: its signature is enough, and
	// nothing less is.
	if w, out := post(r, map[string]any{"node_id": "pc-1", "public_key": k.pub}, hdr); out["code"] != "signature_required" {
		t.Fatalf("unblocked, unsigned: %d %v", w.Code, out)
	}
	if n, ok := reg.Get("pc-1"); !ok || n.Online {
		t.Fatalf("unblocked node %+v (found %v), want it listed as offline", n, ok)
	}
	if w, out := post(r, k.body(t, "pc-1", ts), nil); w.Code != http.StatusOK {
		t.Fatalf("after unblocking: %d %v", w.Code, out)
	}
}

// A reinstalled computer may take the old one's name. What the old one still
// has must not pass for it.
func TestATokenIsForOneKeyPair(t *testing.T) {
	r, reg, m := setup(t, EnrollOptions{AllowOpen: true})
	_, old := post(r, newKey(t).body(t, "pc-1", testNow.Unix()), nil)
	if _, err := m.ValidateToken(old["access_token"].(string)); err != nil {
		t.Fatalf("the token of a registered computer: %v", err)
	}
	if err := reg.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	_, now := post(r, newKey(t).body(t, "pc-1", testNow.Unix()), nil)
	if _, err := m.ValidateToken(now["access_token"].(string)); err != nil {
		t.Fatalf("the token of the new computer: %v", err)
	}
	if _, _, err := m.RefreshToken(now["refresh_token"].(string)); err != nil {
		t.Fatalf("refreshing the new computer's: %v", err)
	}
	if _, err := m.ValidateToken(old["access_token"].(string)); err == nil {
		t.Error("the old computer's token opens the new one")
	}
	if _, _, err := m.RefreshToken(old["refresh_token"].(string)); err == nil {
		t.Error("the old computer refreshes a token for the new one")
	}
}
