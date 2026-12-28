package recordings

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"maps"
	"net/http"
	"net/http/httptest"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
)

type fakeNodes struct {
	mu   sync.Mutex
	meta map[string]map[string]string
}

func (f *fakeNodes) Metadata(id string) (map[string]string, bool) {
	f.mu.Lock()
	defer f.mu.Unlock()
	m, ok := f.meta[id]
	return maps.Clone(m), ok
}

func (f *fakeNodes) UpdateMetadata(id string, changes map[string]string) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	for k, v := range changes {
		if v == "" {
			delete(f.meta[id], k)
		} else {
			f.meta[id][k] = v
		}
	}
	return nil
}

const (
	known    = "20261225-201500"
	listJSON = `[{"id":"20261225-201500","startedAt":"2026-12-25T20:15:00Z","durationMs":61000,"sizeBytes":%d,"width":1366,"height":768,"type":"video/mp4"},
	 {"id":"../../etc","startedAt":"2026-12-25T20:15:00Z","sizeBytes":1,"type":"video/mp4"},
	 {"id":"20261225-201501","startedAt":"2026-12-25T20:15:01Z","sizeBytes":1,"type":"text/html"}]`
)

// fixture is a control plane with one computer, "pc", whose agent answers
// like the real one: with a request of its own.
type fixture struct {
	t     *testing.T
	s     *Service
	url   string
	media []byte

	mu     sync.Mutex
	now    time.Time
	online bool
	silent bool
	delay  time.Duration
	as     string // the node whose token the agent uses
	extra  int    // bytes too many in an answer
	asked  []request
	status []int // of the agent's answers
	agents sync.WaitGroup
}

func newFixture(t *testing.T) *fixture {
	gin.SetMode(gin.TestMode)
	f := &fixture{t: t, media: make([]byte, 5<<20+123), now: time.Now(), online: true, as: "pc"}
	for i := range f.media {
		f.media[i] = byte(i * 31 >> 3)
	}
	nodes := &fakeNodes{meta: map[string]map[string]string{"pc": {metaRecordings: "true"}, "old": {}}}
	f.s = New(nodes, Options{
		SendToAgent:   f.toAgent,
		AnswerTimeout: 2 * time.Second,
		Now:           func() time.Time { f.mu.Lock(); defer f.mu.Unlock(); return f.now },
	})
	router := gin.New()
	agents := router.Group("", func(c *gin.Context) { c.Set(auth.CtxNodeID, c.GetHeader("Node")) })
	f.s.RegisterRoutes(router, router, agents, router)
	server := httptest.NewUnstartedServer(router)
	server.Config.WriteTimeout = 300 * time.Millisecond
	server.Start()
	f.url = server.URL
	t.Cleanup(func() { f.agents.Wait(); server.Close() })
	return f
}

func (f *fixture) toAgent(nodeID string, message []byte) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	if !f.online {
		return false
	}
	var m struct {
		Type    string  `json:"type"`
		Payload request `json:"payload"`
	}
	if err := json.Unmarshal(message, &m); err != nil || m.Type != "recording-request" || nodeID != "pc" {
		f.t.Errorf("unexpected message to %s: %s", nodeID, message)
	}
	f.asked = append(f.asked, m.Payload)
	if f.silent {
		return true
	}
	f.agents.Add(1)
	go f.answer(m.Payload, f.delay, f.as, f.extra)
	return true
}

func (f *fixture) answer(r request, delay time.Duration, as string, extra int) {
	defer f.agents.Done()
	time.Sleep(delay)
	var body []byte
	query := ""
	switch {
	case r.Op == "list":
		body = fmt.Appendf(nil, listJSON, len(f.media))
	case r.Recording != known:
		query = "?error=not_found"
	case r.Op == "read":
		body = append(bytes.Clone(f.media[r.Offset:min(r.Offset+r.Length, int64(len(f.media)))]), make([]byte, extra)...)
	}
	req, _ := http.NewRequest(http.MethodPost, f.url+"/recordings/answers/"+r.ID+query, bytes.NewReader(body))
	req.Header.Set("Node", as)
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		f.t.Errorf("the agent's answer: %v", err)
		return
	}
	res.Body.Close()
	f.mu.Lock()
	f.status = append(f.status, res.StatusCode)
	f.mu.Unlock()
}

func (f *fixture) call(method, path string, header ...string) (*http.Response, []byte) {
	f.t.Helper()
	req, _ := http.NewRequest(method, f.url+path, nil)
	for i := 0; i < len(header); i += 2 {
		req.Header.Set(header[i], header[i+1])
	}
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		f.t.Fatal(err)
	}
	defer res.Body.Close()
	body, err := io.ReadAll(res.Body)
	if err != nil {
		body = append(body, "\n"+err.Error()...)
	}
	return res, body
}

func (f *fixture) want(method, path string, status int, code string) {
	f.t.Helper()
	res, body := f.call(method, path)
	var got struct{ Code string }
	_ = json.Unmarshal(body, &got)
	if res.StatusCode != status || got.Code != code {
		f.t.Errorf("%s %s: got %d %q, want %d %q", method, path, res.StatusCode, got.Code, status, code)
	}
}

func (f *fixture) link() string {
	f.t.Helper()
	res, body := f.call(http.MethodPost, "/nodes/pc/recordings/"+known+"/link")
	var got struct{ Link string }
	if err := json.Unmarshal(body, &got); err != nil || res.StatusCode != http.StatusOK || len(got.Link) < 40 {
		f.t.Fatalf("link: %d %s", res.StatusCode, body)
	}
	return "/recordings/play/" + got.Link + "/PC%202026-12-25.mp4"
}

func TestListKeepsWhatIsARecording(t *testing.T) {
	f := newFixture(t)
	res, body := f.call(http.MethodGet, "/nodes/pc/recordings")
	want := fmt.Sprintf(`{"recordings":[{"id":"20261225-201500","startedAt":"2026-12-25T20:15:00Z","durationMs":61000,"sizeBytes":%d,"width":1366,"height":768,"type":"video/mp4"}]}`, len(f.media))
	if res.StatusCode != http.StatusOK || string(body) != want {
		t.Errorf("got %d %s", res.StatusCode, body)
	}
}

func TestRefusals(t *testing.T) {
	f := newFixture(t)
	f.want(http.MethodGet, "/nodes/nobody/recordings", http.StatusNotFound, "node_not_found")
	f.want(http.MethodGet, "/nodes/old/recordings", http.StatusConflict, "not_supported")
	f.want(http.MethodPost, "/nodes/pc/recordings/20200101-000000/link", http.StatusNotFound, "recording_not_found")
	f.want(http.MethodDelete, "/nodes/pc/recordings/20200101-000000", http.StatusNotFound, "recording_not_found")
	f.want(http.MethodDelete, "/nodes/pc/recordings/..%5Cx", http.StatusNotFound, "recording_not_found")
	f.want(http.MethodGet, "/recordings/play/guess/x.mp4", http.StatusNotFound, "link_expired")
	f.want(http.MethodPost, "/recordings/answers/guess", http.StatusNotFound, "not_asked")

	f.mu.Lock()
	f.online = false
	f.mu.Unlock()
	f.want(http.MethodGet, "/nodes/pc/recordings", http.StatusConflict, "agent_offline")
}

func TestOnlyTheAskedComputerAnswers(t *testing.T) {
	f := newFixture(t)
	f.s.opts.AnswerTimeout = 200 * time.Millisecond
	f.as = "old"
	f.want(http.MethodGet, "/nodes/pc/recordings", http.StatusGatewayTimeout, "agent_timeout")
	f.agents.Wait()
	if !reflect.DeepEqual(f.status, []int{http.StatusNotFound}) {
		t.Errorf("another computer's answer got %v", f.status)
	}
	if len(f.s.questions) != 0 {
		t.Errorf("%d questions are left", len(f.s.questions))
	}
}

func TestPlay(t *testing.T) {
	f := newFixture(t)
	f.delay = 100 * time.Millisecond // all blocks together outlast the server's write timeout
	path := f.link()

	res, body := f.call(http.MethodGet, path)
	if res.StatusCode != http.StatusOK || !bytes.Equal(body, f.media) {
		t.Errorf("whole: %d, %d bytes", res.StatusCode, len(body))
	}
	for name, want := range map[string]string{
		"Content-Type": "video/mp4", "Accept-Ranges": "bytes", "Cache-Control": "private, no-store",
		"X-Content-Type-Options": "nosniff", "Content-Disposition": "",
	} {
		if got := res.Header.Get(name); got != want {
			t.Errorf("%s is %q", name, got)
		}
	}
	var blocks []int64
	for _, r := range f.asked[1:] {
		blocks = append(blocks, r.Length)
	}
	if want := []int64{256 << 10, 512 << 10, 1 << 20, 2 << 20, int64(len(f.media)) - 3840<<10}; !reflect.DeepEqual(blocks, want) {
		t.Errorf("blocks %v, want %v", blocks, want)
	}

	res, body = f.call(http.MethodGet, path+"?download=1", "Range", "bytes=1000000-1500000", "If-Range", res.Header.Get("ETag"))
	if res.StatusCode != http.StatusPartialContent || !bytes.Equal(body, f.media[1000000:1500001]) ||
		res.Header.Get("Content-Range") != fmt.Sprintf("bytes 1000000-1500000/%d", len(f.media)) || res.Header.Get("Content-Disposition") != "attachment" {
		t.Errorf("range: %d, %d bytes, %v", res.StatusCode, len(body), res.Header)
	}

	before := len(f.asked)
	res, _ = f.call(http.MethodHead, path)
	if res.ContentLength != int64(len(f.media)) || len(f.asked) != before {
		t.Errorf("HEAD: length %d, asked %d times", res.ContentLength, len(f.asked)-before)
	}
}

func TestAnAnswerOfTheWrongLengthIsNotPassedOn(t *testing.T) {
	f := newFixture(t)
	path := f.link()
	f.agents.Wait() // the status of the list's answer comes before the next one
	f.extra = 1
	_, body := f.call(http.MethodGet, path)
	if !strings.HasSuffix(string(body), "unexpected EOF") || len(body) > 100 {
		t.Errorf("got %d bytes", len(body))
	}
	f.agents.Wait()
	if got := f.status[len(f.status)-1]; got != http.StatusBadRequest {
		t.Errorf("the agent was told %d", got)
	}
}

func TestLinksExpireUnlessUsed(t *testing.T) {
	f := newFixture(t)
	path := f.link()
	later := func(d time.Duration) { f.mu.Lock(); f.now = f.now.Add(d); f.mu.Unlock() }
	for range 3 {
		later(linkTTL - time.Minute)
		if res, _ := f.call(http.MethodHead, path); res.StatusCode != http.StatusOK {
			t.Fatalf("got %d", res.StatusCode)
		}
	}
	later(linkTTL)
	f.want(http.MethodGet, path, http.StatusNotFound, "link_expired")
}

func TestDelete(t *testing.T) {
	f := newFixture(t)
	path := f.link()
	if res, body := f.call(http.MethodDelete, "/nodes/pc/recordings/"+known); res.StatusCode != http.StatusNoContent {
		t.Fatalf("got %d %s", res.StatusCode, body)
	}
	last := f.asked[len(f.asked)-1]
	if last.Op != "delete" || last.Recording != known {
		t.Errorf("asked for %+v", last)
	}
	f.want(http.MethodGet, path, http.StatusNotFound, "link_expired")
}

func TestAgentsSayWhetherTheyRecord(t *testing.T) {
	f := newFixture(t)
	supported := func() string { m, _ := f.s.nodes.Metadata("pc"); return m[metaRecordings] }
	if f.s.HandleAgentMessage("pc", "join", nil) || supported() != "" {
		t.Error("an agent that connects has not said that it records")
	}
	if !f.s.HandleAgentMessage("pc", "recording-info", nil) || supported() != "true" {
		t.Error("recording-info was not kept")
	}
	if f.s.HandleAgentMessage("pc", "offer", nil) {
		t.Error("took a message that is not about recordings")
	}
}

func TestALinkEndsWithTheRightToTheComputer(t *testing.T) {
	f := newFixture(t)
	path := f.link()
	f.s.opts.May = func(string, string) bool { return false }
	f.want(http.MethodGet, path, http.StatusNotFound, "link_expired")
}

func TestOneUserDoesNotTakeEveryLink(t *testing.T) {
	s := newFixture(t).s
	for n := range maxLinksOf {
		if _, err := s.addLink("greedy", "pc-1", Recording{}); err != nil {
			t.Fatalf("link %d: %v", n, err)
		}
	}
	if _, err := s.addLink("greedy", "pc-1", Recording{}); !errors.Is(err, errTooManyLinks) {
		t.Errorf("one too many: %v", err)
	}
	if _, err := s.addLink("other", "pc-1", Recording{}); err != nil {
		t.Errorf("somebody else: %v", err)
	}
}
