package mesh

// Path reports: every meshd tells the control plane, a few times a minute,
// how it reaches each of its peers (direct UDP or through a DERP relay,
// latency, last WireGuard handshake, traffic). The panel shows them.
//
// The reports are a node's own view and are only displayed; nothing in the
// mesh acts on them. They live in memory: after a restart the panel shows
// paths again once the nodes have reported (within reportInterval).

import (
	"fmt"
	"math"
	"net/http"
	"net/netip"
	"net/url"
	"slices"
	"sort"
	"sync"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
)

// Limits on a report.
const (
	// MaxReportPeers is the most peers one report may list.
	MaxReportPeers = 1024
	maxReportBody  = 512 << 10
	maxDERPURLLen  = 256
	maxReportDERPs = 16
	// reportStaleAfter: an older report is shown as stale. meshd reports
	// every 15 s and on path changes.
	reportStaleAfter = 60 * time.Second
	// maxLatencyMs caps a reported latency (one minute).
	maxLatencyMs = 60_000
)

// Path types.
const (
	PathDirect = "direct"
	PathDERP   = "derp"
	PathNone   = "none"
)

// StatusReport is POST /api/v1/mesh/status: the node's view of its paths.
// Keep in step with apps/meshd/control/report.go.
type StatusReport struct {
	// NodeKey is the node's current WireGuard key; a report from an engine
	// that has since been replaced is refused.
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
	NodeKey string `json:"node_key"`
	// Path is direct, derp or none (no traffic to the peer yet).
	Path string `json:"path"`
	// Addr is the peer's UDP address on a direct path.
	Addr string `json:"addr,omitempty"`
	// LatencyMs is the disco round trip on a direct path.
	LatencyMs float64 `json:"latency_ms,omitempty"`
	// DERP is the relay used to reach the peer when there is no direct path.
	DERP          string    `json:"derp,omitempty"`
	Active        bool      `json:"active"`
	LastHandshake time.Time `json:"last_handshake,omitzero"`
	RxBytes       uint64    `json:"rx_bytes"`
	TxBytes       uint64    `json:"tx_bytes"`
}

// PeerPath is a reported path with the peer resolved to a node.
type PeerPath struct {
	NodeID        string    `json:"node_id"`
	Name          string    `json:"name"`
	Path          string    `json:"path"`
	Addr          string    `json:"addr,omitempty"`
	LatencyMs     float64   `json:"latency_ms,omitempty"`
	DERP          string    `json:"derp,omitempty"`
	Active        bool      `json:"active"`
	LastHandshake time.Time `json:"last_handshake,omitzero"`
	RxBytes       uint64    `json:"rx_bytes"`
	TxBytes       uint64    `json:"tx_bytes"`
}

// NodePaths is one node's last report for GET /api/v1/mesh/paths.
type NodePaths struct {
	NodeID string `json:"node_id"`
	Name   string `json:"name"`
	// Addresses are the node's mesh addresses (IPv4, IPv6).
	Addresses []string `json:"addresses"`
	Online    bool     `json:"online"`
	// ReportedAt is zero when the node has not reported since the control
	// plane started (for example an older meshd).
	ReportedAt time.Time `json:"reported_at,omitzero"`
	// Stale: the report is older than a minute (the node may be offline).
	Stale bool         `json:"stale"`
	DERP  []DERPReport `json:"derp"`
	Peers []PeerPath   `json:"peers"`
}

// PathsResponse is GET /api/v1/mesh/paths.
type PathsResponse struct {
	// Disabled is the reason the mesh is off; empty when it is on.
	Disabled string      `json:"disabled,omitempty"`
	Nodes    []NodePaths `json:"nodes"`
}

type storedReport struct {
	at    time.Time
	derp  []DERPReport
	peers []PeerPath // Name is filled in when read
}

// Reports keeps each node's last path report.
type Reports struct {
	store *Store

	mu     sync.Mutex
	byNode map[string]*storedReport
}

// NewReports returns an empty report book for the nodes of s.
func NewReports(s *Store) *Reports {
	return &Reports{store: s, byNode: make(map[string]*storedReport)}
}

// resolvePeerKeys checks that nodeID is logged in with nodeKey and maps
// the given peer keys to node IDs; unknown keys and the node's own key are
// left out.
func (s *Store) resolvePeerKeys(nodeID, nodeKey string, keys []string) (map[string]string, error) {
	meta, ok := s.opts.Lookup(nodeID)
	if !ok {
		return nil, ErrNodeUnknown
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	e, ok := s.nodes[nodeID]
	if !ok || !e.loggedIn || e.nodeKey != nodeKey {
		return nil, ErrNotLoggedIn
	}
	if !approvedFor(e, meta) {
		// A node that is not in the mesh has no paths to report.
		return nil, ErrNotApproved
	}
	out := make(map[string]string, len(keys))
	for _, k := range keys {
		if id, ok := s.byKey[k]; ok && id != nodeID {
			out[k] = id
		}
	}
	return out, nil
}

func cleanDERPURL(s string) string {
	if s == "" || len(s) > maxDERPURLLen {
		return ""
	}
	u, err := url.Parse(s)
	if err != nil || u.Host == "" || u.User != nil {
		return ""
	}
	switch u.Scheme {
	case "ws", "wss", "http", "https":
		return s
	}
	return ""
}

// Record stores a node's report. Peers the control plane does not know
// (or the node itself) are dropped; malformed fields are cleared.
func (r *Reports) Record(nodeID string, rep StatusReport) error {
	if len(rep.Peers) > MaxReportPeers {
		return fmt.Errorf("%w: at most %d peers", ErrBadRequest, MaxReportPeers)
	}
	if err := parseKey(rep.NodeKey); err != nil {
		return err
	}
	keys := make([]string, 0, len(rep.Peers))
	for _, p := range rep.Peers {
		keys = append(keys, p.NodeKey)
	}
	ids, err := r.store.resolvePeerKeys(nodeID, rep.NodeKey, keys)
	if err != nil {
		return err
	}
	now := r.store.opts.Now()

	peers := make([]PeerPath, 0, len(rep.Peers))
	seen := make(map[string]bool, len(rep.Peers))
	for _, p := range rep.Peers {
		id, ok := ids[p.NodeKey]
		if !ok || seen[id] {
			continue
		}
		seen[id] = true
		pp := PeerPath{NodeID: id, Path: p.Path, Active: p.Active, RxBytes: p.RxBytes, TxBytes: p.TxBytes, DERP: cleanDERPURL(p.DERP)}
		switch p.Path {
		case PathDirect:
			if ap, err := netip.ParseAddrPort(p.Addr); err == nil && ap.Port() != 0 {
				pp.Addr = netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port()).String()
			}
			if p.LatencyMs > 0 && !math.IsInf(p.LatencyMs, 0) {
				pp.LatencyMs = math.Round(min(p.LatencyMs, maxLatencyMs)*1000) / 1000
			}
		case PathDERP:
		default:
			pp.Path = PathNone
		}
		// A handshake cannot be in the future (allow for clock skew).
		if !p.LastHandshake.IsZero() && p.LastHandshake.Before(now.Add(5*time.Minute)) {
			pp.LastHandshake = p.LastHandshake.UTC()
		}
		peers = append(peers, pp)
	}

	derps := make([]DERPReport, 0, min(len(rep.DERP), maxReportDERPs))
	for _, d := range rep.DERP {
		if len(derps) == maxReportDERPs {
			break
		}
		if u := cleanDERPURL(d.URL); u != "" {
			derps = append(derps, DERPReport{URL: u, Home: d.Home, Connected: d.Connected})
		}
	}

	r.mu.Lock()
	defer r.mu.Unlock()
	r.byNode[nodeID] = &storedReport{at: now, derp: derps, peers: peers}
	return nil
}

// Paths returns every mesh node with its last report, in the store's
// order (by address). Reports of nodes that are gone are dropped.
func (r *Reports) Paths() []NodePaths {
	list := r.store.List()
	names := make(map[string]string, len(list))
	for _, n := range list {
		names[n.NodeID] = n.Name
	}
	now := r.store.opts.Now()

	r.mu.Lock()
	defer r.mu.Unlock()
	for id := range r.byNode {
		if _, ok := names[id]; !ok {
			delete(r.byNode, id)
		}
	}
	out := make([]NodePaths, 0, len(list))
	for _, n := range list {
		np := NodePaths{NodeID: n.NodeID, Name: n.Name, Addresses: n.Addresses, Online: n.Online, DERP: []DERPReport{}, Peers: []PeerPath{}}
		if rep, ok := r.byNode[n.NodeID]; ok {
			np.ReportedAt = rep.at
			np.Stale = !n.Online || now.Sub(rep.at) > reportStaleAfter
			np.DERP = append(np.DERP, rep.derp...)
			for _, p := range rep.peers {
				name, ok := names[p.NodeID]
				if !ok {
					continue // deleted since
				}
				p.Name = name
				np.Peers = append(np.Peers, p)
			}
			sort.SliceStable(np.Peers, func(i, j int) bool { return np.Peers[i].Name < np.Peers[j].Name })
		}
		out = append(out, np)
	}
	return out
}

// registerReportRoutes mounts
//
//	POST /mesh/status   node token: the node's path report
//	GET  /mesh/paths    panel users: the last report of the nodes they see
func registerReportRoutes(g *gin.RouterGroup, o HandlerOptions) {
	if o.Reports == nil {
		o.Reports = NewReports(o.Store)
	}
	reports := o.Reports
	g.POST("/mesh/status", o.AuthMgr.GinMiddleware(), auth.RequireKind(auth.KindNode), func(c *gin.Context) {
		id := nodeID(c)
		if !admit(c, o, id) {
			return
		}
		c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, maxReportBody)
		var rep StatusReport
		if err := c.ShouldBindJSON(&rep); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
			return
		}
		if err := reports.Record(id, rep); err != nil {
			writeError(c, err)
			return
		}
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})
	g.GET("/mesh/paths", o.AuthMgr.GinMiddleware(), auth.RequireKind(auth.KindUser), func(c *gin.Context) {
		nodes := slices.DeleteFunc(reports.Paths(), func(n NodePaths) bool { return !o.Visible(c, n.NodeID) })
		for i := range nodes {
			nodes[i].Peers = slices.DeleteFunc(nodes[i].Peers, func(p PeerPath) bool { return !o.Visible(c, p.NodeID) })
		}
		c.JSON(http.StatusOK, PathsResponse{Disabled: o.Disabled, Nodes: nodes})
	})
}
