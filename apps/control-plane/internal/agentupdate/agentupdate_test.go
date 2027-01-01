package agentupdate

import (
	"context"
	"encoding/json"
	"maps"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
)

type fakeNodes map[string]map[string]string

func (f fakeNodes) Metadata(id string) (map[string]string, bool) {
	m, ok := f[id]
	return maps.Clone(m), ok
}

func (f fakeNodes) UpdateMetadata(id string, changes map[string]string) error {
	for k, v := range changes {
		if v == "" {
			delete(f[id], k)
		} else {
			f[id][k] = v
		}
	}
	return nil
}

const releases = `[
 {"tag_name":"agent-v1.0.9","assets":[{"name":"uzakekran-agent-1.0.9.zip"},{"name":"UzakEkran-Agent-1.0.9-win-x64.zip","size":9}]},
 {"tag_name":"agent-v1.0.12","assets":[{"name":"uzakekran-agent-1.0.12.zip"},{"name":"UzakEkran-Agent-1.0.12-win-x64.zip","size":12}]},
 {"tag_name":"agent-v1.0.30","draft":true,"assets":[{"name":"uzakekran-agent-1.0.30.zip"}]},
 {"tag_name":"agent-v1.0.31","prerelease":true,"assets":[{"name":"uzakekran-agent-1.0.31.zip"}]},
 {"tag_name":"agent-v1.0.32","assets":[{"name":"something-else.zip"}]},
 {"tag_name":"v2.0.0","assets":[]}
]`

type fixture struct {
	s       *Service
	nodes   fakeNodes
	sent    []string
	online  bool
	now     time.Time
	calls   atomic.Int32
	failing atomic.Bool
	router  *gin.Engine
}

func newFixture(t *testing.T) *fixture {
	gin.SetMode(gin.TestMode)
	f := &fixture{
		nodes:  fakeNodes{"pc": {}},
		online: true,
		now:    time.Date(2026, 12, 26, 1, 0, 0, 0, time.UTC),
	}
	github := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		f.calls.Add(1)
		if r.URL.Path != "/repos/"+DefaultRepo+"/releases" || r.Header.Get("User-Agent") == "" {
			t.Errorf("unexpected request %s", r.URL)
		}
		if f.failing.Load() {
			w.WriteHeader(http.StatusForbidden)
			return
		}
		_, _ = w.Write([]byte(releases))
	}))
	t.Cleanup(github.Close)
	f.s = New(f.nodes, Options{
		APIBase: github.URL,
		Now:     func() time.Time { return f.now },
		SendToAgent: func(_ string, msg []byte) bool {
			if f.online {
				f.sent = append(f.sent, string(msg))
			}
			return f.online
		},
	})
	f.router = gin.New()
	f.s.RegisterRoutes(f.router, f.router)
	return f
}

// agent delivers a message as the signaling loop does.
func (f *fixture) agent(msg string) bool {
	var m struct{ Type string }
	_ = json.Unmarshal([]byte(msg), &m)
	return f.s.HandleAgentMessage("pc", m.Type, []byte(msg))
}

func (f *fixture) post(t *testing.T, id, version string) (int, string) {
	t.Helper()
	w := httptest.NewRecorder()
	f.router.ServeHTTP(w, httptest.NewRequest(http.MethodPost, "/nodes/"+id+"/update",
		strings.NewReader(`{"version":"`+version+`"}`)))
	var body struct{ Code, State string }
	_ = json.Unmarshal(w.Body.Bytes(), &body)
	return w.Code, body.Code + body.State
}

func (f *fixture) expect(t *testing.T, status int, code, id, version string) {
	t.Helper()
	if got, gotCode := f.post(t, id, version); got != status || gotCode != code {
		t.Fatalf("POST %s %s = %d %q, want %d %q", id, version, got, gotCode, status, code)
	}
}

func (f *fixture) state() string {
	m := f.nodes["pc"]
	return m[metaState] + " " + m[metaTarget] + " " + m[metaMessage]
}

// A release from before the package was published on its own has nothing to
// download; the computers can still update to it.
func TestNoDownloadWithoutThePackage(t *testing.T) {
	github := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		_, _ = w.Write([]byte(`[{"tag_name":"agent-v1.0.5","assets":[{"name":"uzakekran-agent-1.0.5.zip"}]},
			{"tag_name":"agent-v1.0.4","assets":[{"name":"uzakekran-agent-1.0.4.zip"},{"name":"UzakEkran-Agent-1.0.4-win-x64.zip","size":4}]}]`))
	}))
	defer github.Close()
	s := New(fakeNodes{}, Options{APIBase: github.URL})
	if got := s.Newest(context.Background()); got != (Release{Version: "1.0.5"}) {
		t.Fatalf("Newest = %+v", got)
	}
}

func TestLatestIsTheHighestPublishedRelease(t *testing.T) {
	f := newFixture(t)
	if got := f.s.Latest(context.Background()); got != "1.0.12" {
		t.Fatalf("Latest = %q", got)
	}
	w := httptest.NewRecorder()
	f.router.ServeHTTP(w, httptest.NewRequest(http.MethodGet, "/agent-release", nil))
	want := `{"download_size":12,"download_url":"https://github.com/sametcevikas-maker/uzak-ekran/releases/download/agent-v1.0.12/UzakEkran-Agent-1.0.12-win-x64.zip","version":"1.0.12"}`
	if w.Body.String() != want {
		t.Fatalf("GET /agent-release = %s", w.Body)
	}
	if f.calls.Load() != 1 {
		t.Fatalf("GitHub asked %d times, want once", f.calls.Load())
	}

	// A failure keeps the last answer, and is not retried at once.
	f.failing.Store(true)
	f.now = f.now.Add(releaseTTL)
	for range 3 {
		if got := f.s.Latest(context.Background()); got != "1.0.12" {
			t.Fatalf("Latest after a failure = %q", got)
		}
	}
	if f.calls.Load() != 2 {
		t.Fatalf("GitHub asked %d times, want 2", f.calls.Load())
	}
}

func TestAnUpdateIsSentOnlyWhenItCanRun(t *testing.T) {
	f := newFixture(t)
	f.expect(t, 400, "bad_version", "pc", "1.0.12; calc")
	f.expect(t, 409, "not_latest", "pc", "1.0.9")
	f.expect(t, 404, "node_not_found", "other", "1.0.12")
	// An agent from before updates reports nothing.
	f.expect(t, 409, "not_updatable", "pc", "1.0.12")
	f.agent(`{"type":"agent-info","version":"1.0.9","updatable":false,"reason":"not_elevated"}`)
	f.expect(t, 409, "not_updatable", "pc", "1.0.12")
	if f.nodes["pc"][metaReason] != "not_elevated" {
		t.Fatalf("metadata = %v", f.nodes["pc"])
	}
	f.agent(`{"type":"agent-info","version":"1.0.12","updatable":true,"reason":""}`)
	f.expect(t, 409, "not_newer", "pc", "1.0.12")

	f.agent(`{"type":"agent-info","version":"1.0.9","updatable":true,"reason":""}`)
	f.online = false
	f.expect(t, 409, "agent_offline", "pc", "1.0.12")
	if f.state() != "  " {
		t.Fatalf("state after a failed send = %q", f.state())
	}
	f.online = true
	f.expect(t, 202, "sent", "pc", "1.0.12")
	if len(f.sent) != 1 || f.sent[0] != `{"type":"update","version":"1.0.12"}` {
		t.Fatalf("sent %v", f.sent)
	}
	f.expect(t, 409, "update_running", "pc", "1.0.12")
	// An update that never answered does not block for ever.
	f.now = f.now.Add(pendingFor)
	f.expect(t, 202, "sent", "pc", "1.0.12")
}

func TestTheAgentsReportsAreShown(t *testing.T) {
	f := newFixture(t)
	f.agent(`{"type":"agent-info","version":"1.0.9","updatable":true}`)
	f.expect(t, 202, "sent", "pc", "1.0.12")

	// The result of an earlier update, repeated on every connect.
	f.agent(`{"type":"update-status","state":"done","version":"1.0.9","message":""}`)
	if f.state() != "sent 1.0.12 " {
		t.Fatalf("state = %q", f.state())
	}
	f.agent(`{"type":"update-status","state":"started","version":"1.0.12","message":""}`)
	if f.state() != "started 1.0.12 " {
		t.Fatalf("state = %q", f.state())
	}
	f.agent(`{"type":"update-status","state":"rolled_back","version":"1.0.12","message":"no connection"}`)
	if f.state() != "rolled_back 1.0.12 no connection" {
		t.Fatalf("state = %q", f.state())
	}
	at := f.nodes["pc"][metaTime]
	f.now = f.now.Add(time.Hour)
	f.agent(`{"type":"update-status","state":"rolled_back","version":"1.0.12","message":"no connection"}`)
	if f.nodes["pc"][metaTime] != at {
		t.Fatalf("a repeated report changed the time")
	}

	for _, bad := range []string{
		`{"type":"update-status","state":"sent","version":"1.0.12"}`,
		`{"type":"update-status","state":"done","version":"<b>"}`,
		`{"type":"update-status","state":5}`,
	} {
		f.agent(bad)
	}
	if f.state() != "rolled_back 1.0.12 no connection" {
		t.Fatalf("state after bad messages = %q", f.state())
	}

	long := strings.Repeat("ş", 300)
	f.agent(`{"type":"update-status","state":"failed","version":"1.0.12","message":"` + long + `"}`)
	if got := f.nodes["pc"][metaMessage]; len(got) > maxMessage || !strings.HasPrefix(long, got) || got == "" {
		t.Fatalf("message not clipped: %d bytes", len(got))
	}
}

func TestJoinForgetsWhatAnOlderConnectionReported(t *testing.T) {
	f := newFixture(t)
	f.agent(`{"type":"agent-info","version":"1.0.9","updatable":true}`)
	// The server still has to answer "join" itself.
	if f.agent(`{"type":"join","peerId":"pc"}`) {
		t.Fatal("join was taken")
	}
	if len(f.nodes["pc"]) != 0 {
		t.Fatalf("metadata = %v", f.nodes["pc"])
	}
	if f.agent(`{"type":"offer","target":"user:a"}`) {
		t.Fatal("offer was taken")
	}
}
