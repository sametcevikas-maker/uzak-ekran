package control

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"sync"
	"testing"
	"time"

	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/magicbind"
)

// reportControl is fakeControl with the report endpoint: it records the
// reports, or answers 404 like a control plane from before path reports.
type reportControl struct {
	*fakeControl
	mu      sync.Mutex
	old     bool
	calls   int
	reports []StatusReport
}

func (f *reportControl) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	if r.URL.Path != "/api/v1/mesh/status" {
		f.fakeControl.ServeHTTP(w, r)
		return
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	f.calls++
	if f.old || r.Header.Get("Authorization") != "Bearer tok" {
		http.NotFound(w, r)
		return
	}
	var rep StatusReport
	if err := json.NewDecoder(r.Body).Decode(&rep); err != nil {
		w.WriteHeader(http.StatusBadRequest)
		return
	}
	f.reports = append(f.reports, rep)
	w.Header().Set("Content-Type", "application/json")
	w.Write([]byte(`{"ok":true}`))
}

func (f *reportControl) snapshot() (int, []StatusReport) {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.calls, append([]StatusReport(nil), f.reports...)
}

func runReportingNode(t *testing.T, rc *reportControl) (engineKey func() key.Public, stop func()) {
	t.Helper()
	srv := httptest.NewServer(rc)
	var mu sync.Mutex
	var eng *engine.Engine
	n := New(Options{
		Client:      &Client{BaseURL: srv.URL, Tokens: staticToken("tok")},
		NodeKey:     key.NewPrivate(),
		DiscoKey:    key.NewPrivate(),
		SaveNodeKey: func(key.Private) error { return nil },
		StateDir:    t.TempDir(),
		NewEngine: func(c engine.Config) (*engine.Engine, error) {
			e, _, err := engine.NewNetstack(c)
			mu.Lock()
			eng = e
			mu.Unlock()
			return e, err
		},
	})
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- n.Run(ctx) }()
	return func() key.Public {
			mu.Lock()
			defer mu.Unlock()
			if eng == nil {
				return key.Public{}
			}
			return eng.NodeKey()
		}, func() {
			cancel()
			<-done
			srv.Close()
		}
}

func TestNodeReportsPaths(t *testing.T) {
	oldInterval := ReportInterval
	ReportInterval = 200 * time.Millisecond
	defer func() { ReportInterval = oldInterval }()
	oldGap := reportMinGap
	reportMinGap = 50 * time.Millisecond
	defer func() { reportMinGap = oldGap }()

	rc := &reportControl{fakeControl: &fakeControl{peerNode: key.NewPrivate().Public(), peerDisco: key.NewPrivate().Public()}}
	engineKey, stop := runReportingNode(t, rc)
	defer stop()

	// The first report goes right after the map is applied, the next ones
	// on the interval (polls tick every 2 s).
	deadline := time.Now().Add(15 * time.Second)
	for {
		if _, reps := rc.snapshot(); len(reps) >= 2 {
			break
		}
		if time.Now().After(deadline) {
			_, reps := rc.snapshot()
			t.Fatalf("got %d reports", len(reps))
		}
		time.Sleep(20 * time.Millisecond)
	}
	_, reps := rc.snapshot()
	rep := reps[0]
	if rep.NodeKey != engineKey().String() {
		t.Fatalf("report key %s, engine %s", rep.NodeKey, engineKey())
	}
	if len(rep.Peers) != 1 || rep.Peers[0].NodeKey != rc.peerNode.String() || rep.Peers[0].Path != magicbind.PathNone ||
		rep.Peers[0].DERP != "ws://127.0.0.1:1/derp" {
		t.Fatalf("peers: %+v", rep.Peers)
	}
	if len(rep.DERP) != 1 || rep.DERP[0].URL != "ws://127.0.0.1:1/derp" || !rep.DERP[0].Home || rep.DERP[0].Connected {
		t.Fatalf("derp: %+v", rep.DERP)
	}
}

func TestNodeStopsReportingToOldControlPlane(t *testing.T) {
	oldInterval := ReportInterval
	ReportInterval = 100 * time.Millisecond
	defer func() { ReportInterval = oldInterval }()
	oldGap := reportMinGap
	reportMinGap = 10 * time.Millisecond
	defer func() { reportMinGap = oldGap }()

	rc := &reportControl{old: true, fakeControl: &fakeControl{peerNode: key.NewPrivate().Public(), peerDisco: key.NewPrivate().Public()}}
	_, stop := runReportingNode(t, rc)
	defer stop()

	deadline := time.Now().Add(10 * time.Second)
	for {
		if calls, _ := rc.snapshot(); calls > 0 {
			break
		}
		if time.Now().After(deadline) {
			t.Fatal("never tried to report")
		}
		time.Sleep(20 * time.Millisecond)
	}
	// Two poll ticks later it has not asked again.
	time.Sleep(4500 * time.Millisecond)
	if calls, _ := rc.snapshot(); calls != 1 {
		t.Fatalf("asked an old control plane %d times", calls)
	}
}

func TestBuildReportAndPathsKey(t *testing.T) {
	peer := key.NewPrivate().Public()
	hs := time.Unix(1_800_000_000, 0)
	st := engine.Status{
		NodeKey: key.NewPrivate().Public(),
		DERP:    []magicbind.DERPStatus{{URL: "wss://d/derp", Home: true, Connected: true}},
		Peers: []engine.PeerStatus{{
			PeerStatus:    magicbind.PeerStatus{NodeKey: peer, Path: magicbind.PathDirect, Addr: netip.MustParseAddrPort("203.0.113.7:41641"), LatencyMs: 12.5, Active: true},
			LastHandshake: hs, RxBytes: 1, TxBytes: 2,
		}},
	}
	rep := buildReport(st)
	p := rep.Peers[0]
	if p.NodeKey != peer.String() || p.Path != "direct" || p.Addr != "203.0.113.7:41641" || p.LatencyMs != 12.5 || !p.LastHandshake.Equal(hs) || p.RxBytes != 1 || p.TxBytes != 2 {
		t.Fatalf("peer: %+v", p)
	}
	k1 := pathsKey(rep)

	// Latency and traffic do not make a report urgent; a path change does.
	st.Peers[0].LatencyMs, st.Peers[0].RxBytes = 40, 99
	if pathsKey(buildReport(st)) != k1 {
		t.Fatal("latency changed the paths key")
	}
	st.Peers[0].Path, st.Peers[0].Addr = magicbind.PathDERP, netip.AddrPort{}
	if pathsKey(buildReport(st)) == k1 {
		t.Fatal("path change did not change the paths key")
	}
	if a := buildReport(st).Peers[0].Addr; a != "" {
		t.Fatalf("relayed peer has address %q", a)
	}
	// JSON: no handshake field before the first handshake.
	st.Peers[0].LastHandshake = time.Time{}
	b, _ := json.Marshal(buildReport(st))
	var raw struct {
		Peers []map[string]any `json:"peers"`
	}
	_ = json.Unmarshal(b, &raw)
	if _, ok := raw.Peers[0]["last_handshake"]; ok {
		t.Fatalf("zero handshake sent: %s", b)
	}
}
