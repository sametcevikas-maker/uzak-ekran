package kvm

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/http/httptest"
	"slices"
	"strings"
	"sync"
	"testing"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/node"
)

type settings struct {
	rows map[string]string
	fail bool
}

func (s *settings) GetSetting(key string) (string, bool, error) {
	v, ok := s.rows[key]
	return v, ok, nil
}

func (s *settings) SetSettings(values map[string]string) error {
	if s.fail {
		return errors.New("disk full")
	}
	for k, v := range values {
		s.rows[k] = v
	}
	return nil
}

// fixture has the computers a, b, c and x, y. The user "ali" may use a, b and c,
// "veli" b, x and y. x is another company's.
type fixture struct {
	t       *testing.T
	s       *Service
	nodes   *node.Registry
	saved   *settings
	company map[string]string
	router  *gin.Engine

	mu   sync.Mutex
	told map[string]string // the last desk each agent was told: "a>b b<a"
}

func newFixture(t *testing.T) *fixture {
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	f := &fixture{
		t: t, nodes: node.NewRegistry(log), saved: &settings{rows: map[string]string{}},
		company: map[string]string{"x": "other"}, told: map[string]string{},
	}
	for _, id := range []string{"a", "b", "c", "x", "y"} {
		if _, err := f.nodes.RegisterSimple(id, "key-"+id, "PC-"+id); err != nil {
			t.Fatal(err)
		}
	}
	f.start()
	return f
}

// start is a control plane that starts with what was saved.
func (f *fixture) start() {
	f.t.Helper()
	users := map[string]string{"ali": "abc", "veli": "bxy"}
	s, err := New(f.nodes, Options{
		Settings:    f.saved,
		SendToAgent: f.receive,
		SameCompany: func(a, b string) bool { return f.company[a] == f.company[b] },
		Visible:     func(c *gin.Context, id string) bool { return strings.Contains(users[c.GetHeader("X-User")], id) },
		Log:         zap.NewNop().Sugar(),
	})
	if err != nil {
		f.t.Fatal(err)
	}
	f.s, f.router = s, gin.New()
	s.RegisterRoutes(f.router)
}

func (f *fixture) receive(id string, raw []byte) bool {
	var m struct {
		Type    string
		Payload struct {
			Self      string
			Computers []deskComputer
		}
	}
	if err := json.Unmarshal(raw, &m); err != nil || m.Type != "kvm-desk" || m.Payload.Self != id {
		f.t.Errorf("unexpected message to %s: %s", id, raw)
	}
	var desk []string
	for _, c := range m.Payload.Computers {
		if c.Name != "PC-"+c.ID {
			f.t.Errorf("name of %s: %q", c.ID, c.Name)
		}
		d := c.ID
		if !c.Online {
			d = "(" + c.ID + ")"
		}
		for i, side := range c.sides() {
			if *side != "" {
				d += string("<>^v"[i]) + *side
			}
		}
		desk = append(desk, d)
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	f.told[id] = strings.Join(desk, " ")
	return true
}

func (f *fixture) agent(id string) {
	if f.s.HandleAgentMessage(id, "join", nil) {
		f.t.Error("join was swallowed")
	}
	if !f.s.HandleAgentMessage(id, "kvm-info", []byte(`{"screens":[{"x":0,"y":0,"width":1920,"height":1080,"primary":true}],"linked":["b","x"]}`)) {
		f.t.Error("kvm-info was not taken")
	}
}

func (f *fixture) call(as, method, body string, status int) map[string]any {
	f.t.Helper()
	req := httptest.NewRequest(method, "/kvm", strings.NewReader(body))
	req.Header.Set("X-User", as)
	w := httptest.NewRecorder()
	f.router.ServeHTTP(w, req)
	if w.Code != status {
		f.t.Errorf("%s by %s: %d %s, want %d", method, as, w.Code, w.Body, status)
	}
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return out
}

// put saves places written like the desks: "a>b b<a c".
func (f *fixture) put(as, places string, status int) map[string]any {
	f.t.Helper()
	var list []string
	for _, p := range strings.Fields(places) {
		fields := map[string]string{}
		for i := 1; i+1 < len(p); i += 2 {
			fields[map[byte]string{'<': "left", '>': "right", '^': "up", 'v': "down"}[p[i]]] = p[i+1 : i+2]
		}
		fields["id"] = p[:1]
		raw, _ := json.Marshal(fields)
		list = append(list, string(raw))
	}
	return f.call(as, "PUT", fmt.Sprintf(`{"on":true,"places":[%s]}`, strings.Join(list, ",")), status)
}

func (f *fixture) wantTold(want map[string]string) {
	f.t.Helper()
	f.mu.Lock()
	defer f.mu.Unlock()
	for id, desk := range want {
		if got, ok := f.told[id]; !ok || got != desk {
			f.t.Errorf("%s was told %q (%v), want %q", id, got, ok, desk)
		}
	}
	if len(f.told) != len(want) {
		f.t.Errorf("told %v, want only %v", f.told, want)
	}
	f.told = map[string]string{}
}

func TestAgentsLearnTheirDesk(t *testing.T) {
	f := newFixture(t)
	f.agent("a")
	f.wantTold(map[string]string{"a": ""})
	f.put("ali", "a>b b<a>c c<b", 200)
	f.wantTold(map[string]string{"a": "a>b (b)<a>c (c)<b"})

	f.agent("b")
	f.wantTold(map[string]string{"a": "a>b b<a>c (c)<b", "b": "a>b b<a>c (c)<b"})
	// What an agent says later about itself is no reason to tell the others.
	f.s.HandleAgentMessage("b", "kvm-info", []byte(`{"paused":true}`))
	f.wantTold(map[string]string{})

	// c's agent is old: it says nothing and is told nothing.
	f.s.HandleAgentMessage("c", "join", nil)
	f.wantTold(map[string]string{})

	f.s.Disconnected("b")
	f.wantTold(map[string]string{"a": "a>b (b)<a>c (c)<b"})
	f.s.Disconnected("c")
	f.wantTold(map[string]string{})

	// Saved: another control plane has it too.
	f.start()
	f.agent("a")
	f.wantTold(map[string]string{"a": "a>b (b)<a>c (c)<b"})

	// Taken apart, both sides learn it.
	f.agent("b")
	f.told = map[string]string{}
	f.put("ali", "a b>c c<b", 200)
	f.wantTold(map[string]string{"a": "", "b": "b>c (c)<b"})
	f.put("ali", "a b>c c<b", 200)
	f.wantTold(map[string]string{})

	f.call("ali", "PUT", `{"on":false,"places":[{"id":"b","right":"c"},{"id":"c","left":"b"}]}`, 200)
	f.wantTold(map[string]string{"b": ""})
	if view := f.call("ali", "GET", "", 200); view["on"] != false || len(view["places"].([]any)) != 2 {
		t.Errorf("switched off: %v", view)
	}
}

func TestOnlyComputersOnOneDeskMaySignal(t *testing.T) {
	f := newFixture(t)
	for _, id := range []string{"a", "b", "c", "y"} {
		f.agent(id)
	}
	want := func(when string, pairs ...string) {
		t.Helper()
		for _, from := range []string{"a", "b", "c", "x", "y"} {
			for _, to := range []string{"a", "b", "c", "x", "y"} {
				if got := f.s.MaySignal(from, to); got != slices.Contains(pairs, from+to) {
					t.Errorf("%s: %s to %s: %v", when, from, to, got)
				}
			}
		}
	}
	want("before")
	f.put("ali", "a>b b>c c", 200) // also when only one of them points at the other
	want("a, b and c", "ab", "ba", "ac", "ca", "bc", "cb")
	f.s.Disconnected("c")
	want("c is away", "ab", "ba")
	f.company["b"] = "other"
	want("b belongs to somebody else now")
	f.company["b"] = ""
	f.s.Forget("b")
	want("b was deleted")
	if places := f.call("ali", "GET", "", 200)["places"].([]any); len(places) != 2 {
		t.Errorf("left: %v", places)
	}
}

func TestPeopleChangeOnlyTheirComputers(t *testing.T) {
	f := newFixture(t)
	f.put("ali", "a>b b<a>c c<b", 200)

	// veli does not see a and c, and changes nothing about them but that b was there.
	view := f.call("veli", "GET", "", 200)
	if raw, _ := json.Marshal(view["places"]); string(raw) != `[{"id":"b","x":0,"y":0}]` {
		t.Errorf("veli sees %s", raw)
	}
	f.put("veli", "a", 404)
	f.put("veli", "b>a", 400)
	f.put("veli", "b>b", 400)
	f.put("veli", "b b", 400)
	f.put("veli", "b>x x<b", 400)
	f.call("veli", "PUT", `{"places":[{"id":"b","x":9999999}]}`, 400)
	f.call("veli", "PUT", `nothing`, 400)
	f.put("ali", "a>b b<a>c c<b", 200)
	f.put("veli", "b>y y<b", 200)
	raw, _ := json.Marshal(f.call("ali", "GET", "", 200)["places"])
	if string(raw) != `[{"id":"a","x":0,"y":0},{"id":"b","x":0,"y":0},{"id":"c","x":0,"y":0}]` {
		t.Errorf("ali sees %s", raw)
	}

	f.saved.fail = true
	f.put("ali", "a>b b<a", 500)
	if got := f.s.places["a"].Right; got != "" {
		t.Errorf("not saved, but a's neighbour is %q", got)
	}
}

func TestPanelSeesTheComputers(t *testing.T) {
	f := newFixture(t)
	f.agent("a")
	f.s.HandleAgentMessage("a", "kvm-info", []byte(`{"screens":[{"x":-1280,"y":0,"width":1280,"height":720},{"width":0,"height":5}],"paused":true,"linked":["b","x"]}`))
	f.s.HandleAgentMessage("b", "kvm-info", []byte(`[]`))
	raw, _ := json.Marshal(f.call("ali", "GET", "", 200)["computers"])
	want := `[{"id":"a","linked":["b"],"paused":true,"ready":true,"screens":[{"height":720,"width":1280,"x":-1280,"y":0}]},` +
		`{"id":"b","linked":[],"paused":false,"ready":false,"screens":[]},{"id":"c","linked":[],"paused":false,"ready":false,"screens":[]}]`
	if string(raw) != want {
		t.Errorf("got  %s\nwant %s", raw, want)
	}
	// A computer that is off keeps the size of its screens.
	f.s.Disconnected("a")
	raw, _ = json.Marshal(f.call("ali", "GET", "", 200)["computers"].([]any)[0])
	if string(raw) != `{"id":"a","linked":[],"paused":false,"ready":false,"screens":[{"height":720,"width":1280,"x":-1280,"y":0}]}` {
		t.Errorf("off: %s", raw)
	}
}
