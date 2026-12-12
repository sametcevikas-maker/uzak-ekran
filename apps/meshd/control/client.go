package control

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"strings"
	"time"
)

// Client calls the control plane's mesh API.
type Client struct {
	BaseURL string
	Tokens  TokenSource
	// HTTP must allow a long poll (about 25 s); nil uses a client with a
	// 60 s timeout.
	HTTP *http.Client
}

var defaultHTTP = &http.Client{Timeout: 60 * time.Second}

// Login sends the node's keys and returns its network map.
func (c *Client) Login(ctx context.Context, req LoginRequest) (*NetMap, error) {
	var nm NetMap
	if err := c.post(ctx, "/api/v1/mesh/login", req, &nm); err != nil {
		return nil, err
	}
	return &nm, nil
}

// Poll waits for a network map newer than req.Version.
func (c *Client) Poll(ctx context.Context, req PollRequest) (*NetMap, error) {
	var nm NetMap
	if err := c.post(ctx, "/api/v1/mesh/poll", req, &nm); err != nil {
		return nil, err
	}
	return &nm, nil
}

func (c *Client) post(ctx context.Context, path string, body, out any) error {
	b, err := json.Marshal(body)
	if err != nil {
		return err
	}
	hc := c.HTTP
	if hc == nil {
		hc = defaultHTTP
	}
	for attempt := 0; ; attempt++ {
		tok, err := c.Tokens.Token(ctx)
		if err != nil {
			return err
		}
		req, err := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(c.BaseURL, "/")+path, bytes.NewReader(b))
		if err != nil {
			return err
		}
		req.Header.Set("Content-Type", "application/json")
		req.Header.Set("Authorization", "Bearer "+tok)
		resp, err := hc.Do(req)
		if err != nil {
			return err
		}
		err = decodeResponse(resp, out)
		resp.Body.Close()
		var ae *APIError
		// A refused token (expired, or the node was deleted): get a new
		// one and try once more.
		if attempt == 0 && errors.As(err, &ae) && ae.Status == http.StatusUnauthorized {
			c.Tokens.Invalidate()
			continue
		}
		return err
	}
}
