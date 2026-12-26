package main

import (
	"bytes"
	"encoding/json"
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

func TestStatusTable(t *testing.T) {
	now := time.Date(2026, 12, 12, 10, 0, 0, 0, time.UTC)
	st := &status{
		Status: engine.Status{
			Addresses: []netip.Prefix{netip.MustParsePrefix("100.64.0.1/32")},
			DERP:      []magicbind.DERPStatus{{URL: "wss://derp.example/derp", Home: true, Connected: true}},
			Peers: []engine.PeerStatus{{
				PeerStatus:    magicbind.PeerStatus{NodeKey: key.NewPrivate().Public(), Path: "direct", Addr: netip.MustParseAddrPort("192.168.1.5:41641"), LatencyMs: 1.25},
				Name:          "pc2",
				AllowedIPs:    []netip.Prefix{netip.MustParsePrefix("100.64.0.2/32")},
				LastHandshake: now.Add(-42 * time.Second),
				RxBytes:       2048,
				TxBytes:       10,
			}},
		},
		TUN:     "UzakMesh",
		Control: &control.State{Connected: true, Name: "pc1", MapVersion: 7},
	}
	var b bytes.Buffer
	printStatus(&b, st, now)
	out := b.String()
	for _, want := range []string{"pc1 100.64.0.1/32  TUN UzakMesh", "harita 7", "(ev) bağlı", "pc2", "100.64.0.2", "doğrudan 192.168.1.5:41641", "1.2 ms", "42 sn önce", "2.0 KB", "10 B"} {
		if !strings.Contains(out, want) {
			t.Errorf("missing %q in:\n%s", want, out)
		}
	}
}

func TestPingAndErrors(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/ping":
			json.NewEncoder(w).Encode(map[string]any{"ip": r.URL.Query().Get("ip"), "rtt_ms": 0.5})
		case "/status":
			w.Write([]byte(`{"tun":"userspace","addresses":["100.64.0.1/32"],"peers":[]}`))
		}
	}))
	defer srv.Close()
	c := &client{base: srv.URL, http: srv.Client()}
	var b bytes.Buffer
	if err := c.ping(&b, "100.64.0.2"); err != nil || !strings.Contains(b.String(), "0.50 ms") {
		t.Fatalf("ping: %v %q", err, b.String())
	}
	b.Reset()
	if err := c.status(&b, false); err != nil || !strings.Contains(b.String(), "Eş yok") {
		t.Fatalf("status: %v %q", err, b.String())
	}
	if err := c.ping(&b, "-f"); err == nil || !strings.Contains(err.Error(), "geçerli bir IP") {
		t.Fatalf("ping with a flag as address: %v", err)
	}
	if got := clean("pc\x1b]0;x\x07\u202e1"); got != "pc?]0;x??1" {
		t.Fatalf("clean: %q", got)
	}
	dead := &client{base: "http://127.0.0.1:1", http: &http.Client{Timeout: time.Second}}
	if err := dead.status(&b, false); err == nil || !strings.Contains(err.Error(), "ulaşılamadı") {
		t.Fatalf("dead meshd: %v", err)
	}
}

func TestSpeed(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost || r.URL.Path != "/speed" || r.Header.Get("X-Uzak-Mesh") == "" {
			http.Error(w, "bad request", http.StatusForbidden)
			return
		}
		if r.URL.Query().Get("ip") != "100.64.0.2" {
			http.Error(w, "no answer", http.StatusBadGateway)
			return
		}
		w.Write([]byte(`{"down":{"mbps":88.04,"loss_percent":0.5,"loaded_ms":51.8},"up":{"mbps":998,"at_limit":true},"idle_ms":51.5,"path":"derp"}`))
	}))
	defer srv.Close()
	c := &client{base: srv.URL, http: srv.Client()}
	var b bytes.Buffer
	if err := c.speed(&b, "100.64.0.2", false); err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{"DERP rölesi", "51.5 ms (boşta)", "İndirme:   88.0 Mbit/s, kayıp %0.5", "Yükleme:   998.0 Mbit/s", "üst sınırı"} {
		if !strings.Contains(b.String(), want) {
			t.Errorf("missing %q in:\n%s", want, b.String())
		}
	}
	if err := c.speed(&b, "100.64.0.3", false); err == nil || !strings.Contains(err.Error(), "udp/41113") {
		t.Errorf("peer that does not answer: %v", err)
	}
	if err := c.speed(&b, "pc2", false); err == nil {
		t.Error("a name was accepted as an address")
	}
}
