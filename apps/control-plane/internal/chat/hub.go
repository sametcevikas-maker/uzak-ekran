package chat

import (
	"encoding/json"
	"net/http"
	"sync"
	"time"

	"github.com/gorilla/websocket"
)

const (
	pingEvery = 25 * time.Second
	// silence is after how long without a sign a panel counts as gone.
	silence   = 70 * time.Second
	writeWait = 10 * time.Second
	// backlog is how many updates may wait for a slow panel.
	backlog = 256
)

// awayAfter is how long somebody still counts as there after their last panel
// closed: reloading a page is not leaving. A variable for the tests.
var awayAfter = 5 * time.Second

// hub keeps the open panels, to tell them what changes.
type hub struct {
	changed func(user string, online bool)

	mu    sync.Mutex
	panel map[string]map[*panel]bool // by account
	// away has the accounts whose last panel closed a moment ago.
	away map[string]*time.Timer
}

// panel is one open page.
type panel struct {
	send chan []byte
	once sync.Once
	gone chan struct{} // closed to end the connection
}

func (p *panel) close() { p.once.Do(func() { close(p.gone) }) }

func newHub(changed func(string, bool)) *hub {
	return &hub{changed: changed, panel: map[string]map[*panel]bool{}, away: map[string]*time.Timer{}}
}

func (h *hub) online(user string) bool {
	h.mu.Lock()
	defer h.mu.Unlock()
	return len(h.panel[user]) > 0 || h.away[user] != nil
}

// users lists the accounts with an open panel.
func (h *hub) users() []string {
	h.mu.Lock()
	defer h.mu.Unlock()
	out := make([]string, 0, len(h.panel))
	for user := range h.panel {
		out = append(out, user)
	}
	return out
}

// send passes an update to all of an account's panels.
func (h *hub) send(user string, update any) {
	data, err := json.Marshal(update)
	if err != nil {
		return // our own types always marshal
	}
	h.mu.Lock()
	defer h.mu.Unlock()
	for p := range h.panel[user] {
		select {
		case p.send <- data:
		default:
			// It does not keep up. It reads everything again when it comes back.
			p.close()
		}
	}
}

func (h *hub) add(user string) *panel {
	p := &panel{send: make(chan []byte, backlog), gone: make(chan struct{})}
	h.mu.Lock()
	first := len(h.panel[user]) == 0
	if first {
		h.panel[user] = map[*panel]bool{}
	}
	h.panel[user][p] = true
	if t := h.away[user]; t != nil {
		t.Stop()
		delete(h.away, user)
		first = false // nobody was told that they left
	}
	h.mu.Unlock()
	if first {
		h.changed(user, true)
	}
	return p
}

func (h *hub) remove(user string, p *panel) {
	p.close()
	h.mu.Lock()
	defer h.mu.Unlock()
	if !h.panel[user][p] {
		return
	}
	delete(h.panel[user], p)
	if len(h.panel[user]) > 0 {
		return
	}
	delete(h.panel, user)
	var t *time.Timer
	t = time.AfterFunc(awayAfter, func() {
		h.mu.Lock()
		still := h.away[user] == t
		if still {
			delete(h.away, user)
		}
		h.mu.Unlock()
		if still {
			h.changed(user, false)
		}
	})
	h.away[user] = t
}

// close ends all of an account's connections.
func (h *hub) close(user string) {
	h.mu.Lock()
	defer h.mu.Unlock()
	for p := range h.panel[user] {
		p.close()
	}
}

// Who opened the socket does not matter: the token inside it does.
var upgrader = websocket.Upgrader{CheckOrigin: func(*http.Request) bool { return true }}

// ServeSocket is a panel's connection. The panel first sends {"token": ...}, is
// told {"type":"ready"}, and from then on gets updates. The token is not in the
// address because addresses end up in logs.
func (s *Service) ServeSocket(w http.ResponseWriter, r *http.Request) {
	ws, err := upgrader.Upgrade(w, r, nil)
	if err != nil {
		return // Upgrade has answered
	}
	defer ws.Close()
	ws.SetReadLimit(16 << 10)
	_ = ws.SetReadDeadline(time.Now().Add(writeWait))
	var hello struct {
		Token string `json:"token"`
	}
	refuse := func() {
		_ = ws.WriteControl(websocket.CloseMessage, websocket.FormatCloseMessage(4401, "sign in"), time.Now().Add(writeWait))
	}
	if ws.ReadJSON(&hello) != nil {
		return
	}
	user, ok := s.opts.Authenticate(hello.Token)
	if !ok {
		refuse()
		return
	}
	if _, ok := s.users.Get(user); !ok {
		refuse()
		return
	}

	p := s.hub.add(user)
	defer s.hub.remove(user, p)
	go func() {
		// Whatever the panel says, usually "pong", means that it is there.
		defer p.close()
		for {
			_ = ws.SetReadDeadline(time.Now().Add(silence))
			if _, _, err := ws.ReadMessage(); err != nil {
				return
			}
		}
	}()

	write := func(data []byte) bool {
		_ = ws.SetWriteDeadline(time.Now().Add(writeWait))
		return ws.WriteMessage(websocket.TextMessage, data) == nil
	}
	if !write([]byte(`{"type":"ready"}`)) {
		return
	}
	ping := time.NewTicker(pingEvery)
	defer ping.Stop()
	for {
		select {
		case <-p.gone:
			return
		case data := <-p.send:
			if !write(data) {
				return
			}
		case <-ping.C:
			// Not a WebSocket ping: the page does not see those, and it too wants
			// to know whether the connection is alive.
			if !write([]byte(`{"type":"ping"}`)) {
				return
			}
		}
	}
}
