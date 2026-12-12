package magicbind

import (
	"net/netip"
	"slices"
	"time"

	"uzek.local/derp/key"
)

// Path types reported in PeerStatus.
const (
	PathDirect = "direct"
	PathDERP   = "derp"
	PathNone   = "none"
)

// Status is a snapshot of the Bind.
type Status struct {
	NodeKey   key.Public       `json:"node_key"`
	DiscoKey  key.Public       `json:"disco_key"`
	Port      uint16           `json:"port"`
	Endpoints []netip.AddrPort `json:"endpoints"`
	DERP      []DERPStatus     `json:"derp"`
	Peers     []PeerStatus     `json:"peers"`
}

// DERPStatus describes one DERP connection.
type DERPStatus struct {
	URL       string `json:"url"`
	Home      bool   `json:"home"`
	Connected bool   `json:"connected"`
	Error     string `json:"error,omitempty"`
}

// PeerStatus describes the path to one peer.
type PeerStatus struct {
	NodeKey key.Public `json:"node_key"`
	// Path is "direct", "derp" or "none" (no traffic yet).
	Path       string         `json:"path"`
	Addr       netip.AddrPort `json:"addr,omitempty"`
	LatencyMs  float64        `json:"latency_ms,omitempty"`
	DERP       string         `json:"derp"`
	DERPMs     float64        `json:"derp_latency_ms,omitempty"`
	Active     bool           `json:"active"`
	Candidates int            `json:"candidates"`
}

// Status returns a snapshot of the Bind's state.
func (b *Bind) Status() Status {
	now := time.Now()
	b.mu.Lock()
	defer b.mu.Unlock()
	st := Status{
		NodeKey:   b.nodePub,
		DiscoKey:  b.discoPub,
		Port:      b.port,
		Endpoints: append([]netip.AddrPort(nil), b.localEPs...),
	}
	for url, d := range b.derps {
		ds := DERPStatus{URL: url, Home: d.home}
		d.mu.Lock()
		ds.Connected = d.connected
		if d.lastErr != nil {
			ds.Error = d.lastErr.Error()
		}
		d.mu.Unlock()
		st.DERP = append(st.DERP, ds)
	}
	for k, p := range b.peers {
		ps := PeerStatus{
			NodeKey:    k,
			DERP:       p.derpURL(b.opts.HomeDERP),
			Active:     p.active(now),
			Candidates: len(p.candidates),
			Path:       PathNone,
		}
		if !p.lastDERPPong.IsZero() {
			ps.DERPMs = ms(p.derpLatency)
		}
		if addr, ok := p.directAddr(now); ok {
			ps.Path, ps.Addr = PathDirect, addr
			ps.LatencyMs = ms(p.candidates[addr].latency)
		} else if !p.lastSend.IsZero() {
			ps.Path = PathDERP
		}
		st.Peers = append(st.Peers, ps)
	}
	slices.SortFunc(st.Peers, func(a, b PeerStatus) int { return slices.Compare(a.NodeKey[:], b.NodeKey[:]) })
	slices.SortFunc(st.DERP, func(a, b DERPStatus) int {
		if a.URL < b.URL {
			return -1
		}
		if a.URL > b.URL {
			return 1
		}
		return 0
	})
	return st
}

// PeerPath returns the current path type to k.
func (b *Bind) PeerPath(k key.Public) string {
	now := time.Now()
	b.mu.Lock()
	defer b.mu.Unlock()
	p := b.peers[k]
	switch {
	case p == nil || p.lastSend.IsZero():
		return PathNone
	case func() bool { _, ok := p.directAddr(now); return ok }():
		return PathDirect
	}
	return PathDERP
}

func ms(d time.Duration) float64 { return float64(d.Microseconds()) / 1000 }
