package control

import (
	"context"
	"errors"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"

	"uzek.local/meshd/engine"
)

// Path reports: the node tells the control plane how it reaches each peer
// (direct or through DERP, latency, last handshake, traffic) so that the
// panel can show it. Reports go every ReportInterval and soon after a path
// changes. They are only displayed; a failed report changes nothing.

// Wire types: keep in step with apps/control-plane/internal/mesh/report.go.

// StatusReport is POST /api/v1/mesh/status.
type StatusReport struct {
	NodeKey string       `json:"node_key"`
	DERP    []DERPReport `json:"derp,omitempty"`
	Peers   []PeerReport `json:"peers"`
}

// DERPReport is one of the node's relay connections.
type DERPReport struct {
	URL       string `json:"url"`
	Home      bool   `json:"home"`
	Connected bool   `json:"connected"`
}

// PeerReport is how the node reaches one peer.
type PeerReport struct {
	NodeKey       string    `json:"node_key"`
	Path          string    `json:"path"` // direct, derp or none
	Addr          string    `json:"addr,omitempty"`
	LatencyMs     float64   `json:"latency_ms,omitempty"`
	DERP          string    `json:"derp,omitempty"`
	Active        bool      `json:"active"`
	LastHandshake time.Time `json:"last_handshake,omitzero"`
	RxBytes       uint64    `json:"rx_bytes"`
	TxBytes       uint64    `json:"tx_bytes"`
}

// Report sends a path report.
func (c *Client) Report(ctx context.Context, rep StatusReport) error {
	return c.post(ctx, "/api/v1/mesh/status", rep, nil)
}

var (
	// ReportInterval is how often a node reports when nothing changes.
	ReportInterval = 15 * time.Second
	// reportMinGap: a path change is reported at most this often.
	reportMinGap = 3 * time.Second
	// reportUnsupportedWait: an older control plane without the report
	// endpoint is asked again after this long.
	reportUnsupportedWait = 30 * time.Minute
)

// reporter is the reporting state of a Node.
type reporter struct {
	mu          sync.Mutex
	busy        bool
	last        time.Time
	lastPaths   string
	pausedUntil time.Time
	warned      bool // logged that the control plane has no report API
	failing     bool // logged a failure; quiet until a report succeeds
}

// buildReport turns an engine snapshot into a report.
func buildReport(st engine.Status) StatusReport {
	rep := StatusReport{NodeKey: st.NodeKey.String(), Peers: make([]PeerReport, 0, len(st.Peers))}
	for _, d := range st.DERP {
		rep.DERP = append(rep.DERP, DERPReport{URL: d.URL, Home: d.Home, Connected: d.Connected})
	}
	for _, p := range st.Peers {
		pr := PeerReport{
			NodeKey:       p.NodeKey.String(),
			Path:          p.Path,
			LatencyMs:     p.LatencyMs,
			DERP:          p.DERP,
			Active:        p.Active,
			LastHandshake: p.LastHandshake,
			RxBytes:       p.RxBytes,
			TxBytes:       p.TxBytes,
		}
		if p.Addr.IsValid() {
			pr.Addr = p.Addr.String()
		}
		rep.Peers = append(rep.Peers, pr)
	}
	return rep
}

// pathsKey is what makes a report worth sending early: each peer's path
// and address, and the relays' connection state. Latency, handshakes and
// traffic change all the time and wait for the next regular report.
func pathsKey(rep StatusReport) string {
	parts := make([]string, 0, len(rep.Peers)+len(rep.DERP))
	for _, p := range rep.Peers {
		parts = append(parts, p.NodeKey+" "+p.Path+" "+p.Addr)
	}
	for _, d := range rep.DERP {
		c := "down"
		if d.Connected {
			c = "up"
		}
		parts = append(parts, d.URL+" "+c)
	}
	slices.Sort(parts)
	return strings.Join(parts, "\n")
}

// maybeReport sends a report when one is due. It runs on Run's goroutine
// (it reads n.eng); the request itself runs in the background.
func (n *Node) maybeReport(ctx context.Context) {
	if n.eng == nil || n.opts.Client == nil {
		return
	}
	r := &n.rep
	now := time.Now()
	r.mu.Lock()
	if r.busy || now.Before(r.pausedUntil) || now.Sub(r.last) < reportMinGap {
		r.mu.Unlock()
		return
	}
	r.mu.Unlock()

	rep := buildReport(n.eng.Status())
	key := pathsKey(rep)

	r.mu.Lock()
	if now.Sub(r.last) < ReportInterval && key == r.lastPaths {
		r.mu.Unlock()
		return
	}
	r.busy, r.last, r.lastPaths = true, now, key
	r.mu.Unlock()

	go func() {
		rctx, cancel := context.WithTimeout(ctx, 10*time.Second)
		defer cancel()
		err := n.opts.Client.Report(rctx, rep)
		r.mu.Lock()
		defer r.mu.Unlock()
		r.busy = false
		if err == nil {
			r.failing = false
			return
		}
		if ctx.Err() != nil {
			return
		}
		var ae *APIError
		if errors.As(err, &ae) && (ae.Status == http.StatusNotFound || ae.Status == http.StatusMethodNotAllowed) {
			// A control plane from before path reports.
			r.pausedUntil = time.Now().Add(reportUnsupportedWait)
			if !r.warned {
				r.warned = true
				n.logf("control: the control plane does not take path reports (older version); the panel will not show paths")
			}
			return
		}
		// The next regular report tries again.
		if !r.failing {
			r.failing = true
			n.logf("control: path report: %v", err)
		}
	}()
}
