package wake

import (
	"encoding/json"
	"fmt"
	"maps"
	"net/http"
	"net/http/httptest"
	"slices"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
)

type fakeNodes struct {
	mu sync.Mutex
	m  map[string]map[string]string
}

func (f *fakeNodes) Metadata(id string) (map[string]string, bool) {
	f.mu.Lock()
	defer f.mu.Unlock()
	m, ok := f.m[id]
	return maps.Clone(m), ok
}

func (f *fakeNodes) UpdateMetadata(id string, changes map[string]string) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	maps.Copy(f.m[id], changes)
	return nil
}

const (
	home   = `{"mac":"%s","subnet":"192.168.1.20/24","gateway":"02-00-00-00-00-01","wired":true}`
	office = `{"mac":"%s","subnet":"192.168.1.0/24","gateway":"02-00-00-00-00-02","wired":true}`
	pcMAC  = "AA-BB-CC-DD-EE-FF"
)

type fixture struct {
	t     *testing.T
	s     *Service
	nodes *fakeNodes
	// reply is what each agent answers; an agent without one says nothing.
	reply  map[string]string
	mu     sync.Mutex
	asked  map[string][]string // the addresses each agent was asked to wake
	router *gin.Engine
}

func newFixture(t *testing.T, ids ...string) *fixture {
	gin.SetMode(gin.TestMode)
	f := &fixture{t: t, nodes: &fakeNodes{m: map[string]map[string]string{}}, reply: map[string]string{}, asked: map[string][]string{}}
	for _, id := range ids {
		f.nodes.m[id] = map[string]string{}
	}
	f.s = New(f.nodes, Options{AnswerTimeout: 200 * time.Millisecond, SendToAgent: func(id string, raw []byte) bool {
		var m struct {
			Type    string
			Payload struct {
				ID   string
				MACs []string
			}
		}
		if err := json.Unmarshal(raw, &m); err != nil || m.Type != "wake" {
			t.Errorf("unexpected message %s", raw)
		}
		f.mu.Lock()
		f.asked[id] = m.Payload.MACs
		f.mu.Unlock()
		if e, ok := f.reply[id]; ok {
			go f.agent(id, fmt.Sprintf(`{"type":"wake-result","id":%q,"error":%q}`, m.Payload.ID, e))
		}
		return id != "gone"
	}})
	f.router = gin.New()
	f.s.RegisterRoutes(f.router)
	return f
}

// agent delivers a message as the signaling loop does.
func (f *fixture) agent(id, msg string) bool {
	var m struct{ Type string }
	_ = json.Unmarshal([]byte(msg), &m)
	return f.s.HandleAgentMessage(id, m.Type, []byte(msg))
}

func (f *fixture) reports(id string, networks ...string) {
	f.t.Helper()
	if !f.agent(id, `{"type":"network-info","networks":[`+join(networks)+`]}`) {
		f.t.Fatal("network-info was not taken")
	}
}

func join(parts []string) string {
	s := ""
	for i, p := range parts {
		if i > 0 {
			s += ","
		}
		s += p
	}
	return s
}

func (f *fixture) expect(status int, want string) {
	f.t.Helper()
	w := httptest.NewRecorder()
	f.router.ServeHTTP(w, httptest.NewRequest(http.MethodPost, "/nodes/pc/wake", nil))
	var body struct{ Code, Via string }
	_ = json.Unmarshal(w.Body.Bytes(), &body)
	if w.Code != status || body.Code+body.Via != want {
		f.t.Fatalf("wake = %d %q, want %d %q", w.Code, body.Code+body.Via, status, want)
	}
}

func on(network, mac string) string { return fmt.Sprintf(network, mac) }

func TestAnAgentOnTheSameNetworkSendsThePacket(t *testing.T) {
	f := newFixture(t, "pc", "server", "away")
	f.reports("pc", on(home, pcMAC), `{"mac":"AA-BB-CC-DD-EE-00","subnet":"10.0.0.5/8","wired":false,"wake":false}`)
	f.agent("pc", `{"type":"join","target":"panel"}`)
	f.reports("server", on(home, "02-00-00-00-00-10"))
	// Another home with the same address range.
	f.reports("away", on(office, "02-00-00-00-00-11"))
	f.reply["server"], f.reply["away"] = "", ""

	f.expect(http.StatusOK, "server")
	if got := f.asked["server"]; !slices.Equal(got, []string{"aa:bb:cc:dd:ee:ff"}) {
		t.Errorf("server was asked to wake %v", got)
	}
	if got, ok := f.asked["away"]; ok {
		t.Errorf("a computer on another network was asked to wake %v", got)
	}
	// What the panel reads.
	want := `[{"mac":"aa:bb:cc:dd:ee:ff","subnet":"192.168.1.0/24","gateway":"02:00:00:00:00:01","wired":true},` +
		`{"mac":"aa:bb:cc:dd:ee:00","subnet":"10.0.0.0/8","wired":false,"wake":false}]`
	if got := f.nodes.m["pc"][metaNetworks]; got != want {
		t.Errorf("saved %s\nwant  %s", got, want)
	}
}

func TestWithoutAGatewayAddressTheSubnetDecides(t *testing.T) {
	f := newFixture(t, "pc", "server")
	f.reports("pc", on(home, pcMAC))
	f.reports("server", `{"mac":"02-00-00-00-00-10","subnet":"192.168.1.0/24","wired":true}`)
	f.reply["server"] = ""
	f.expect(http.StatusOK, "server")
}

func TestSaysWhyItCannotWake(t *testing.T) {
	f := newFixture(t)
	f.expect(http.StatusNotFound, "node_not_found")

	f = newFixture(t, "pc", "server", "gone")
	f.reports("server", on(home, "02-00-00-00-00-10"))
	f.expect(http.StatusConflict, "no_address")

	// The computer itself is no sender, even while its connection still looks open.
	f.reports("pc", on(home, pcMAC))
	f.agent("server", `{"type":"join"}`) // an older agent now: sends no network-info
	f.expect(http.StatusConflict, "no_sender")
	f.reports("gone", on(home, "02-00-00-00-00-12"))
	f.expect(http.StatusConflict, "no_sender")

	f.reports("server", on(home, "02-00-00-00-00-10"))
	f.expect(http.StatusGatewayTimeout, "no_answer")
	f.reply["server"] = "no network"
	f.expect(http.StatusBadGateway, "not_sent")
}

func TestOneSenderIsEnough(t *testing.T) {
	f := newFixture(t, "pc", "broken", "server")
	f.reports("pc", on(home, pcMAC))
	f.reports("broken", on(home, "02-00-00-00-00-12"))
	f.reports("server", on(home, "02-00-00-00-00-10"))
	f.reply["broken"], f.reply["server"] = "no network", ""
	f.expect(http.StatusOK, "server")
}

func TestKeepsTheLastNetworksAndRefusesBrokenOnes(t *testing.T) {
	f := newFixture(t, "pc")
	f.reports("pc", on(home, pcMAC))
	saved := f.nodes.m["pc"][metaNetworks]
	f.reports("pc")
	f.reports("pc", `{"mac":"nonsense","subnet":"192.168.1.0/24"}`, `{"mac":"AA-BB-CC-DD-EE-FF","subnet":"here"}`, on("{\"mac\":\"%s\",\"subnet\":\"fe80::/64\"}", pcMAC))
	f.agent("pc", `{"type":"network-info","networks":7}`)
	if got := f.nodes.m["pc"][metaNetworks]; got != saved {
		t.Errorf("saved %s, want %s", got, saved)
	}

	// An answer nobody waits for, and other messages.
	if !f.agent("pc", `{"type":"wake-result","id":"old"}`) || f.agent("pc", `{"type":"offer"}`) {
		t.Error("wrong messages taken")
	}
}

func TestOnlyTheSameCompanyIsAsked(t *testing.T) {
	f := newFixture(t, "pc", "stranger", "colleague")
	f.s.opts.SameCompany = func(_, other string) bool { return other != "stranger" }
	f.reports("pc", on(home, pcMAC))
	f.reports("stranger", on(home, "02-00-00-00-00-10"))
	f.reply["stranger"], f.reply["colleague"] = "", ""
	f.expect(http.StatusConflict, "no_sender")

	f.reports("colleague", on(home, "02-00-00-00-00-11"))
	f.expect(http.StatusOK, "colleague")
	// Who may not see the computer that helped does not hear its name.
	f.s.opts.Visible = func(_ *gin.Context, id string) bool { return id != "colleague" }
	f.expect(http.StatusOK, "")
	if f.asked["stranger"] != nil {
		t.Fatal("another company's computer was asked")
	}
}
