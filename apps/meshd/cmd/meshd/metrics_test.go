package main

import (
	"bytes"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"
	"time"

	"uzek.local/derp/key"
	"uzek.local/meshd/control"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/magicbind"
)

func TestMetrics(t *testing.T) {
	st := &engine.Status{
		DERP: []magicbind.DERPStatus{{URL: `wss://d"x/derp`, Home: true, Connected: true}},
		Peers: []engine.PeerStatus{{
			PeerStatus:    magicbind.PeerStatus{NodeKey: key.NewPrivate().Public(), Path: "derp"},
			AllowedIPs:    []netip.Prefix{netip.MustParsePrefix("100.64.0.2/32")},
			LastHandshake: time.Unix(1700000000, 0),
			RxBytes:       5,
		}},
	}
	cs := &control.State{Connected: true, MapVersion: 3, KeyExpiry: time.Unix(1800000000, 0)}
	var b bytes.Buffer
	writeMetrics(&b, "UzakMesh", st, cs, &filterStats{Accepted: 9, Dropped: 2})
	out := b.String()
	for _, want := range []string{
		`uzakmesh_info{version="dev",tun="UzakMesh"} 1`,
		`uzakmesh_engine_up 1`,
		`uzakmesh_control_connected 1`,
		`uzakmesh_netmap_version 3`,
		`uzakmesh_node_key_expiry_timestamp_seconds 1800000000`,
		`uzakmesh_filter_packets_total{verdict="dropped"} 2`,
		`uzakmesh_derp_connected{url="wss://d\"x/derp",home="true"} 1`,
		`uzakmesh_peers 1`,
		`uzakmesh_peer_path{peer="100.64.0.2",path="derp"} 1`,
		`uzakmesh_peer_path{peer="100.64.0.2",path="direct"} 0`,
		`uzakmesh_peer_receive_bytes_total{peer="100.64.0.2"} 5`,
		`uzakmesh_peer_last_handshake_timestamp_seconds{peer="100.64.0.2"} 1700000000`,
	} {
		if !strings.Contains(out, want) {
			t.Errorf("missing %s in:\n%s", want, out)
		}
	}
	b.Reset()
	writeMetrics(&b, "userspace", nil, nil, nil)
	if !strings.Contains(b.String(), "uzakmesh_engine_up 0") || strings.Contains(b.String(), "uzakmesh_peers") {
		t.Fatalf("no engine:\n%s", b.String())
	}
}

func TestHostCheck(t *testing.T) {
	h := hostCheck("127.0.0.1:41112", http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {}))
	for host, want := range map[string]int{
		"127.0.0.1:41112":        200,
		"localhost:41112":        200,
		"LOCALHOST":              200,
		"[::1]:41112":            200,
		"127.0.0.2":              200,
		"evil.example.com":       403,
		"evil.example.com:41112": 403,
		"10.0.0.5:41112":         403,
		"":                       403,
	} {
		r := httptest.NewRequest("GET", "/status", nil)
		r.Host = host
		w := httptest.NewRecorder()
		h.ServeHTTP(w, r)
		if w.Code != want {
			t.Errorf("Host %q: %d, want %d", host, w.Code, want)
		}
	}
}
