package derpserver

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"sync"
	"time"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/key"
)

// ControlVerifier lets the relay serve only nodes that the control plane
// knows: it asks POST <URL>/api/v1/mesh/derp/verify for each new client
// and caches the answer briefly. Errors refuse the client (fail closed).
type ControlVerifier struct {
	// URL is the control plane's base URL, e.g. http://control-plane:8080.
	URL string
	// Key is the shared verify key (UZEK_DERP_VERIFY_KEY).
	Key    string
	Client *http.Client
	// AllowTTL and DenyTTL bound how long answers are cached.
	AllowTTL time.Duration
	DenyTTL  time.Duration

	mu       sync.Mutex
	cache    map[key.Public]verdict
	inflight map[key.Public]*verifyCall
}

// verifyCall lets concurrent checks of one key share a request.
type verifyCall struct {
	done    chan struct{}
	allowed bool
	err     error
}

type verdict struct {
	allowed bool
	until   time.Time
}

const maxVerifyCache = 16384

// ErrNotAllowed is returned for nodes the control plane does not know.
var ErrNotAllowed = errors.New("node is not allowed by the control plane")

// Verify implements VerifyFunc.
func (v *ControlVerifier) Verify(ctx context.Context, node key.Public, _ derpproto.ClientInfo) error {
	now := time.Now()
	v.mu.Lock()
	if c, ok := v.cache[node]; ok && now.Before(c.until) {
		v.mu.Unlock()
		if c.allowed {
			return nil
		}
		return ErrNotAllowed
	}
	if call, ok := v.inflight[node]; ok {
		v.mu.Unlock()
		select {
		case <-call.done:
		case <-ctx.Done():
			return ctx.Err()
		}
		if call.err != nil {
			return call.err
		}
		if !call.allowed {
			return ErrNotAllowed
		}
		return nil
	}
	call := &verifyCall{done: make(chan struct{})}
	if v.inflight == nil {
		v.inflight = make(map[key.Public]*verifyCall)
	}
	v.inflight[node] = call
	v.mu.Unlock()

	allowed, err := v.ask(ctx, node)
	if err != nil {
		err = fmt.Errorf("verifying with control plane: %w", err)
	}
	v.mu.Lock()
	delete(v.inflight, node)
	call.allowed, call.err = allowed, err
	close(call.done)
	v.mu.Unlock()
	if err != nil {
		return err
	}
	ttl := v.DenyTTL
	if ttl <= 0 {
		ttl = 5 * time.Second
	}
	if allowed {
		if ttl = v.AllowTTL; ttl <= 0 {
			ttl = time.Minute
		}
	}
	v.mu.Lock()
	if v.cache == nil {
		v.cache = make(map[key.Public]verdict)
	}
	if len(v.cache) >= maxVerifyCache {
		v.evictLocked(now)
	}
	v.cache[node] = verdict{allowed: allowed, until: now.Add(ttl)}
	v.mu.Unlock()
	if !allowed {
		return ErrNotAllowed
	}
	return nil
}

// evictLocked makes room: expired answers first, then refusals (cheap to
// ask again and what a flood of random keys produces), then everything.
func (v *ControlVerifier) evictLocked(now time.Time) {
	for k, c := range v.cache {
		if !now.Before(c.until) {
			delete(v.cache, k)
		}
	}
	if len(v.cache) < maxVerifyCache {
		return
	}
	for k, c := range v.cache {
		if !c.allowed {
			delete(v.cache, k)
		}
	}
	if len(v.cache) >= maxVerifyCache {
		v.cache = make(map[key.Public]verdict)
	}
}

func (v *ControlVerifier) ask(ctx context.Context, node key.Public) (bool, error) {
	body, _ := json.Marshal(map[string]string{"node_key": node.String()})
	ctx, cancel := context.WithTimeout(ctx, 5*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(v.URL, "/")+"/api/v1/mesh/derp/verify", bytes.NewReader(body))
	if err != nil {
		return false, err
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("Authorization", "Bearer "+v.Key)
	client := v.Client
	if client == nil {
		client = http.DefaultClient
	}
	resp, err := client.Do(req)
	if err != nil {
		return false, err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return false, fmt.Errorf("control plane answered %s", resp.Status)
	}
	var out struct {
		Allowed bool `json:"allowed"`
	}
	if err := json.NewDecoder(io.LimitReader(resp.Body, 4096)).Decode(&out); err != nil {
		return false, err
	}
	return out.Allowed, nil
}
