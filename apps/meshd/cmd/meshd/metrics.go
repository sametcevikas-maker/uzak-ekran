package main

import (
	"fmt"
	"io"
	"sort"
	"strconv"
	"strings"

	"uzek.local/meshd/control"
	"uzek.local/meshd/engine"
)

// writeMetrics writes the node's state in the Prometheus text format.
func writeMetrics(w io.Writer, tun string, st *engine.Status, cs *control.State, fs *filterStats) {
	m := &metricWriter{w: w}
	m.help("uzakmesh_info", "gauge", "meshd version and network stack.")
	m.sample("uzakmesh_info", labels{"version", version, "tun", tun}, 1)

	m.help("uzakmesh_engine_up", "gauge", "1 when the WireGuard engine runs.")
	m.sample("uzakmesh_engine_up", nil, b2f(st != nil))

	if cs != nil {
		m.help("uzakmesh_control_connected", "gauge", "1 when the last control plane exchange succeeded.")
		m.sample("uzakmesh_control_connected", nil, b2f(cs.Connected))
		m.help("uzakmesh_pending_approval", "gauge", "1 while the node waits for a panel user to approve it.")
		m.sample("uzakmesh_pending_approval", nil, b2f(cs.PendingApproval))
		m.help("uzakmesh_netmap_version", "gauge", "Version of the last network map from the control plane.")
		m.sample("uzakmesh_netmap_version", nil, float64(cs.MapVersion))
		if !cs.KeyExpiry.IsZero() {
			m.help("uzakmesh_node_key_expiry_timestamp_seconds", "gauge", "When the node key expires (meshd rotates it before).")
			m.sample("uzakmesh_node_key_expiry_timestamp_seconds", nil, float64(cs.KeyExpiry.Unix()))
		}
	}
	if fs != nil {
		m.help("uzakmesh_filter_packets_total", "counter", "Packets from peers checked by the ACL packet filter.")
		m.sample("uzakmesh_filter_packets_total", labels{"verdict", "accepted"}, float64(fs.Accepted))
		m.sample("uzakmesh_filter_packets_total", labels{"verdict", "dropped"}, float64(fs.Dropped))
	}
	if st == nil {
		return
	}

	m.help("uzakmesh_derp_connected", "gauge", "1 when the DERP relay connection is up.")
	for _, d := range toDERPRows(st) {
		m.sample("uzakmesh_derp_connected", labels{"url", d.url, "home", fmt.Sprint(d.home)}, b2f(d.connected))
	}

	peers := append([]engine.PeerStatus(nil), st.Peers...)
	sort.Slice(peers, func(i, j int) bool { return peerLabel(peers[i]) < peerLabel(peers[j]) })
	m.help("uzakmesh_peers", "gauge", "Configured peers.")
	m.sample("uzakmesh_peers", nil, float64(len(peers)))

	m.help("uzakmesh_peer_path", "gauge", "1 for the peer's current path (direct, derp or none).")
	for _, p := range peers {
		for _, path := range []string{"direct", "derp", "none"} {
			m.sample("uzakmesh_peer_path", labels{"peer", peerLabel(p), "path", path}, b2f(p.Path == path))
		}
	}
	m.help("uzakmesh_peer_latency_seconds", "gauge", "Last measured round trip on the direct path.")
	for _, p := range peers {
		if p.LatencyMs > 0 {
			m.sample("uzakmesh_peer_latency_seconds", labels{"peer", peerLabel(p)}, p.LatencyMs/1000)
		}
	}
	m.help("uzakmesh_peer_receive_bytes_total", "counter", "WireGuard bytes received from the peer.")
	for _, p := range peers {
		m.sample("uzakmesh_peer_receive_bytes_total", labels{"peer", peerLabel(p)}, float64(p.RxBytes))
	}
	m.help("uzakmesh_peer_transmit_bytes_total", "counter", "WireGuard bytes sent to the peer.")
	for _, p := range peers {
		m.sample("uzakmesh_peer_transmit_bytes_total", labels{"peer", peerLabel(p)}, float64(p.TxBytes))
	}
	m.help("uzakmesh_peer_last_handshake_timestamp_seconds", "gauge", "Last WireGuard handshake with the peer (0: none yet).")
	for _, p := range peers {
		v := 0.0
		if !p.LastHandshake.IsZero() {
			v = float64(p.LastHandshake.Unix())
		}
		m.sample("uzakmesh_peer_last_handshake_timestamp_seconds", labels{"peer", peerLabel(p)}, v)
	}
}

type derpRow struct {
	url       string
	home      bool
	connected bool
}

func toDERPRows(st *engine.Status) []derpRow {
	out := make([]derpRow, 0, len(st.DERP))
	for _, d := range st.DERP {
		out = append(out, derpRow{url: d.URL, home: d.Home, connected: d.Connected})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].url < out[j].url })
	return out
}

// peerLabel names a peer by its mesh address (stable, unique, low cardinality)
// and falls back to its key.
func peerLabel(p engine.PeerStatus) string {
	if len(p.AllowedIPs) > 0 {
		return p.AllowedIPs[0].Addr().String()
	}
	return p.NodeKey.ShortString()
}

func b2f(b bool) float64 {
	if b {
		return 1
	}
	return 0
}

type labels []string // name, value pairs

type metricWriter struct{ w io.Writer }

func (m *metricWriter) help(name, typ, help string) {
	fmt.Fprintf(m.w, "# HELP %s %s\n# TYPE %s %s\n", name, help, name, typ)
}

func (m *metricWriter) sample(name string, ls labels, v float64) {
	var b strings.Builder
	b.WriteString(name)
	if len(ls) > 0 {
		b.WriteByte('{')
		for i := 0; i+1 < len(ls); i += 2 {
			if i > 0 {
				b.WriteByte(',')
			}
			fmt.Fprintf(&b, "%s=\"%s\"", ls[i], escapeLabel(ls[i+1]))
		}
		b.WriteByte('}')
	}
	fmt.Fprintf(m.w, "%s %s\n", b.String(), strconv.FormatFloat(v, 'f', -1, 64))
}

func escapeLabel(s string) string {
	return strings.NewReplacer(`\`, `\\`, `"`, `\"`, "\n", `\n`).Replace(s)
}
