package control

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"
)

// TokenSource supplies the node's access token for the control plane.
type TokenSource interface {
	// Token returns a valid access token.
	Token(ctx context.Context) (string, error)
	// Invalidate drops the current token after the server refused it.
	Invalidate()
}

// TokenFile reads the token from a file at every use. The Windows agent,
// which supervises meshd, writes its own node token there and refreshes
// it.
type TokenFile string

// Token implements TokenSource.
func (f TokenFile) Token(context.Context) (string, error) {
	b, err := os.ReadFile(string(f))
	if err != nil {
		return "", err
	}
	t := strings.TrimSpace(string(b))
	if t == "" {
		return "", fmt.Errorf("%s is empty", string(f))
	}
	return t, nil
}

// Invalidate implements TokenSource.
func (TokenFile) Invalidate() {}

// Enroller registers meshd as a node by itself (Linux, macOS, or Windows
// without the agent). It proves its identity with a P-256 machine key kept
// in the state directory, exactly like the Windows agent does, so a node
// ID can only be re-registered by whoever holds that key.
type Enroller struct {
	BaseURL       string
	HTTP          *http.Client
	StateDir      string
	EnrollmentKey string
	Hostname      string

	mu        sync.Mutex
	nodeID    string
	machine   *ecdsa.PrivateKey
	access    string
	accessExp time.Time
	refresh   string
}

// NodeID returns the node ID, creating it on first use.
func (e *Enroller) NodeID() (string, error) {
	e.mu.Lock()
	defer e.mu.Unlock()
	return e.loadLocked()
}

func (e *Enroller) loadLocked() (string, error) {
	if e.nodeID != "" {
		return e.nodeID, nil
	}
	if err := os.MkdirAll(e.StateDir, 0o700); err != nil {
		return "", err
	}
	idPath := filepath.Join(e.StateDir, "node_id")
	if b, err := os.ReadFile(idPath); err == nil {
		e.nodeID = strings.TrimSpace(string(b))
	} else if errors.Is(err, os.ErrNotExist) {
		var r [4]byte
		_, _ = rand.Read(r[:])
		e.nodeID = "mesh-" + sanitize(e.Hostname) + "-" + hex.EncodeToString(r[:])
		if err := os.WriteFile(idPath, []byte(e.nodeID+"\n"), 0o600); err != nil {
			return "", err
		}
	} else {
		return "", err
	}
	keyPath := filepath.Join(e.StateDir, "machine.key")
	if b, err := os.ReadFile(keyPath); err == nil {
		blk, _ := pem.Decode(b)
		if blk == nil {
			return "", fmt.Errorf("%s: not PEM", keyPath)
		}
		k, err := x509.ParseECPrivateKey(blk.Bytes)
		if err != nil {
			return "", fmt.Errorf("%s: %w", keyPath, err)
		}
		e.machine = k
	} else if errors.Is(err, os.ErrNotExist) {
		k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
		if err != nil {
			return "", err
		}
		der, err := x509.MarshalECPrivateKey(k)
		if err != nil {
			return "", err
		}
		if err := os.WriteFile(keyPath, pem.EncodeToMemory(&pem.Block{Type: "EC PRIVATE KEY", Bytes: der}), 0o600); err != nil {
			return "", err
		}
		e.machine = k
	} else {
		return "", err
	}
	return e.nodeID, nil
}

func sanitize(h string) string {
	var b strings.Builder
	for _, r := range strings.ToLower(h) {
		switch {
		case r >= 'a' && r <= 'z', r >= '0' && r <= '9', r == '-':
			b.WriteRune(r)
		default:
			b.WriteByte('-')
		}
		if b.Len() >= 48 {
			break
		}
	}
	if b.Len() == 0 {
		return "node"
	}
	return b.String()
}

// Token implements TokenSource: the cached token, a refreshed one, or a
// new enrollment.
func (e *Enroller) Token(ctx context.Context) (string, error) {
	e.mu.Lock()
	defer e.mu.Unlock()
	if e.access != "" && time.Until(e.accessExp) > 30*time.Second {
		return e.access, nil
	}
	if e.refresh != "" {
		var out tokenResponse
		if err := e.postLocked(ctx, "/api/v1/auth/refresh", map[string]string{"refresh_token": e.refresh}, nil, &out); err == nil {
			e.setLocked(out)
			return e.access, nil
		}
		e.refresh = ""
	}
	if err := e.enrollLocked(ctx); err != nil {
		return "", err
	}
	return e.access, nil
}

// Invalidate implements TokenSource. The refresh token is kept; if it is
// refused too, the node enrolls again.
func (e *Enroller) Invalidate() {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.access = ""
}

type tokenResponse struct {
	NodeID       string `json:"node_id"`
	AccessToken  string `json:"access_token"`
	RefreshToken string `json:"refresh_token"`
	ExpiresIn    int64  `json:"expires_in"`
}

func (e *Enroller) setLocked(t tokenResponse) {
	e.access, e.refresh = t.AccessToken, t.RefreshToken
	ttl := time.Duration(t.ExpiresIn) * time.Second
	if ttl <= 0 {
		ttl = 5 * time.Minute
	}
	e.accessExp = time.Now().Add(ttl)
}

// enrollLocked signs "uzak-ekran-register\n{id}\n{pubkey}\n{unix}" with the
// machine key (see apps/control-plane/internal/node/enroll.go).
func (e *Enroller) enrollLocked(ctx context.Context) error {
	id, err := e.loadLocked()
	if err != nil {
		return err
	}
	spki, err := x509.MarshalPKIXPublicKey(&e.machine.PublicKey)
	if err != nil {
		return err
	}
	pub := base64.StdEncoding.EncodeToString(spki)
	ts := time.Now().Unix()
	digest := sha256.Sum256([]byte("uzak-ekran-register\n" + id + "\n" + pub + "\n" + strconv.FormatInt(ts, 10)))
	sig, err := ecdsa.SignASN1(rand.Reader, e.machine, digest[:])
	if err != nil {
		return err
	}
	body := map[string]any{
		"node_id":    id,
		"public_key": pub,
		"hostname":   e.Hostname,
		"timestamp":  ts,
		"signature":  base64.StdEncoding.EncodeToString(sig),
	}
	hdr := map[string]string{}
	if e.EnrollmentKey != "" {
		hdr["X-Enrollment-Key"] = e.EnrollmentKey
	}
	var out tokenResponse
	if err := e.postLocked(ctx, "/api/v1/register", body, hdr, &out); err != nil {
		return fmt.Errorf("enrolling as %s: %w%s", id, err, enrollHint(err, e.EnrollmentKey != ""))
	}
	e.setLocked(out)
	return nil
}

// enrollHint says what to change when the control plane refuses the
// enrollment key or this node, or has no key and so takes no registrations.
func enrollHint(err error, sentKey bool) string {
	var ae *APIError
	if errors.As(err, &ae) && ae.Code == "enrollment_key" {
		switch ae.Reason {
		case "used", "expired", "revoked":
			return " (create a new one-time key in the panel and set it as enrollment_key in meshd.json)"
		}
	}
	switch {
	case IsCode(err, "node_blocked"):
		return " (unblock it on the panel's Cihaz Kaydı page, or set a new one-time key as enrollment_key in meshd.json)"
	case IsCode(err, "enrollment_closed"):
		return " (the control plane has no enrollment key: its administrator must set UZEK_ENROLLMENT_KEY)"
	case IsCode(err, "enrollment_key") && !sentKey:
		return " (set enrollment_key in meshd.json, or UZEK_ENROLLMENT_KEY, to a one-time key from the panel or the control plane's key)"
	case IsCode(err, "enrollment_key"):
		return " (enrollment_key / UZEK_ENROLLMENT_KEY does not match the control plane's key and is not a one-time key from the panel)"
	}
	return ""
}

func (e *Enroller) postLocked(ctx context.Context, path string, body any, hdr map[string]string, out any) error {
	b, err := json.Marshal(body)
	if err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(e.BaseURL, "/")+path, bytes.NewReader(b))
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", "application/json")
	for k, v := range hdr {
		req.Header.Set(k, v)
	}
	hc := e.HTTP
	if hc == nil {
		hc = http.DefaultClient
	}
	resp, err := hc.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	return decodeResponse(resp, out)
}

// APIError is a non-200 answer from the control plane.
type APIError struct {
	Status  int
	Code    string
	Reason  string // with code enrollment_key: used, expired, revoked, ...
	Message string
}

func (e *APIError) Error() string {
	if e.Code != "" {
		return fmt.Sprintf("control plane: %d %s: %s", e.Status, e.Code, e.Message)
	}
	return fmt.Sprintf("control plane: %d: %s", e.Status, e.Message)
}

// IsCode reports whether err is an APIError with that code.
func IsCode(err error, code string) bool {
	var ae *APIError
	return errors.As(err, &ae) && ae.Code == code
}

func decodeResponse(resp *http.Response, out any) error {
	data, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return err
	}
	if resp.StatusCode != http.StatusOK {
		var e struct {
			Error  string `json:"error"`
			Code   string `json:"code"`
			Reason string `json:"reason"`
		}
		_ = json.Unmarshal(data, &e)
		return &APIError{Status: resp.StatusCode, Code: e.Code, Reason: e.Reason, Message: e.Error}
	}
	if out == nil {
		return nil
	}
	return json.Unmarshal(data, out)
}
