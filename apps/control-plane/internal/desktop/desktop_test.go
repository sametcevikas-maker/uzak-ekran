package desktop

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"maps"
	"net"
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/golang-jwt/jwt/v5"
	"github.com/gorilla/websocket"

	"uzek.local/control-plane/internal/auth"
)

func TestInstructionRoundTrip(t *testing.T) {
	want := []string{"clipboard", "", "şifre 🔑", "a,b;c.d"}
	raw := encodeInstruction(want[0], want[1:]...)
	if got := string(raw); got != "9.clipboard,0.,7.şifre 🔑,7.a,b;c.d;" {
		t.Fatalf("encoded %q", got)
	}
	ir := newInstructionReader(io.MultiReader(bytes.NewReader(raw), bytes.NewReader(encodeInstruction("sync", "1"))))
	gotRaw, got, err := ir.next()
	if err != nil || !slices.Equal(got, want) || !bytes.Equal(gotRaw, raw) {
		t.Fatalf("next() = %q, %q, %v", gotRaw, got, err)
	}
	if _, got, err = ir.next(); err != nil || got[0] != "sync" {
		t.Fatalf("second instruction: %q, %v", got, err)
	}
	if _, _, err = ir.next(); err != io.EOF {
		t.Fatalf("at the end: %v, want EOF", err)
	}
}

func TestInstructionReaderRejects(t *testing.T) {
	for name, in := range map[string]string{
		"no length":      ".sync;",
		"not a length":   "x.sync;",
		"wrong length":   "3.sync;",
		"huge length":    "9999999.sync;",
		"over the limit": "70000." + strings.Repeat("a", 70000) + ";",
		"not UTF-8":      "1.\xff;",
	} {
		if _, _, err := newInstructionReader(strings.NewReader(in)).next(); !errors.Is(err, errBadInstruction) {
			t.Errorf("%s: %v", name, err)
		}
	}
	if _, _, err := newInstructionReader(strings.NewReader("4.sy")).next(); !errors.Is(err, io.ErrUnexpectedEOF) {
		t.Errorf("cut off: %v", err)
	}
}

func TestParseAddress(t *testing.T) {
	for in, want := range map[string]string{
		"100.64.0.10":         "100.64.0.10:3389",
		" 192.168.1.5:3390 ":  "192.168.1.5:3390",
		"PCSAMET":             "PCSAMET:3389",
		"pc.tail1234.ts.net":  "pc.tail1234.ts.net:3389",
		"fd7a:115c::1":        "[fd7a:115c::1]:3389",
		"[fd7a:115c::1]:4000": "[fd7a:115c::1]:4000",
	} {
		if got, err := parseAddress(in); err != nil || got != want {
			t.Errorf("parseAddress(%q) = %q, %v; want %q", in, got, err, want)
		}
	}
	for _, in := range []string{"", ":3389", "a b", "pc:0", "pc:99999", "pc:x", "http://pc", "-pc", "pc/..", "a;b"} {
		if got, err := parseAddress(in); err == nil {
			t.Errorf("parseAddress(%q) = %q, want an error", in, got)
		}
	}
}

func TestReportKeepsUsableAddresses(t *testing.T) {
	meta := Report{State: "on", Port: 3390, Addresses: []string{
		"100.64.0.10", "127.0.0.1", "169.254.3.4", "::1", "fe80::1", "192.168.1.5", "100.64.0.10", "x", "0.0.0.0", "224.0.0.1",
	}}.metadata()
	if got := candidates(meta); !slices.Equal(got, []string{"100.64.0.10:3390", "192.168.1.5:3390"}) {
		t.Errorf("candidates = %v", got)
	}
	meta[metaManual] = "pc:3389"
	if got := candidates(meta); !slices.Equal(got, []string{"pc:3389"}) {
		t.Errorf("the address set in the panel must win: %v", got)
	}
	if got := candidates(nil); len(got) != 0 {
		t.Errorf("unknown computer: %v", got)
	}
}

func TestSplitUsername(t *testing.T) {
	for in, want := range map[string][2]string{
		`samet`:             {"samet", ""},
		`.\samet`:           {"samet", ""},
		`PC\samet`:          {"samet", "PC"},
		`samet@example.com`: {"samet@example.com", ""},
	} {
		if u, d := splitUsername(in); u != want[0] || d != want[1] {
			t.Errorf("splitUsername(%q) = %q, %q", in, u, d)
		}
	}
}

func TestFirstReachable(t *testing.T) {
	dial := func(ctx context.Context, _, addr string) (net.Conn, error) {
		switch addr {
		case "hangs":
			<-ctx.Done()
			return nil, ctx.Err()
		case "good":
			a, _ := net.Pipe()
			return a, nil
		}
		return nil, errors.New("refused")
	}
	if got := firstReachable(t.Context(), dial, []string{"hangs", "refuses", "good"}); got != "good" {
		t.Errorf("got %q", got)
	}
	ctx, cancel := context.WithTimeout(t.Context(), 50*time.Millisecond)
	defer cancel()
	if got := firstReachable(ctx, dial, []string{"refuses", "hangs"}); got != "" {
		t.Errorf("got %q, want none", got)
	}
}

// ---- the whole gateway against a stand-in guacd ----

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
	m, ok := f.meta[id]
	if !ok {
		return errors.New("node not found")
	}
	for k, v := range changes {
		if v == "" {
			delete(m, k)
		} else {
			m[k] = v
		}
	}
	return nil
}

// fakeGuacd accepts connections, does the server side of the handshake and
// hands each connection over with the parameters it was given.
type guacdConn struct {
	net.Conn
	ir     *instructionReader
	params map[string]string
	size   []string
}

func fakeGuacd(t *testing.T) (addr string, conns chan guacdConn) {
	t.Helper()
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	conns = make(chan guacdConn, 4)
	names := []string{"VERSION_1_5_0", "hostname", "port", "username", "password", "domain", "security", "server-layout", "new-in-this-guacd"}
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			go func() {
				gc := guacdConn{Conn: c, ir: newInstructionReader(c), params: map[string]string{}}
				if args, err := gc.ir.expect("select"); err != nil || args[0] != "rdp" {
					t.Errorf("select: %v, %v", args, err)
				}
				c.Write(encodeInstruction("args", names...))
				for {
					_, el, err := gc.ir.next()
					if err != nil {
						t.Errorf("handshake: %v", err)
						return
					}
					switch el[0] {
					case "size":
						gc.size = el[1:]
					case "connect":
						for i, v := range el[1:] {
							gc.params[names[i]] = v
						}
						c.Write(encodeInstruction("ready", "$conn-1"))
						conns <- gc
						return
					}
				}
			}()
		}
	}()
	return l.Addr().String(), conns
}

type gateway struct {
	*httptest.Server
	svc   *Service
	nodes *fakeNodes
	conns chan guacdConn
}

func newGateway(t *testing.T, opts Options) *gateway {
	t.Helper()
	gin.SetMode(gin.TestMode)
	g := &gateway{nodes: &fakeNodes{meta: map[string]map[string]string{"pc": {}}}}
	if opts.GuacdAddr == "" {
		opts.GuacdAddr, g.conns = fakeGuacd(t)
	} else if opts.GuacdAddr == "off" {
		opts.GuacdAddr = ""
	}
	g.svc = New(g.nodes, opts)
	r := gin.New()
	admin := r.Group("/api/v1", func(c *gin.Context) {
		user := c.GetHeader("X-User")
		if user == "" {
			user = "samet"
		}
		c.Set(auth.CtxClaims, &auth.Claims{RegisteredClaims: jwt.RegisteredClaims{Subject: user}, Kind: auth.KindUser})
	})
	g.svc.RegisterRoutes(admin, admin, r.Group("/api/v1"))
	g.Server = httptest.NewServer(r)
	t.Cleanup(g.Close)
	return g
}

func (g *gateway) call(t *testing.T, method, path, body string) (int, map[string]any) {
	t.Helper()
	req, _ := http.NewRequest(method, g.URL+"/api/v1"+path, strings.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer res.Body.Close()
	var out map[string]any
	json.NewDecoder(res.Body).Decode(&out)
	return res.StatusCode, out
}

// rdpServer is a port that accepts connections, and nothing else.
func rdpServer(t *testing.T) string {
	t.Helper()
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			c.Close()
		}
	}()
	return l.Addr().String()
}

const loginBody = `{"username":".\\samet","password":"gizli, şifre;","width":1600,"height":900}`

func (g *gateway) open(t *testing.T) (*websocket.Conn, guacdConn) {
	t.Helper()
	status, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody)
	if status != http.StatusCreated {
		t.Fatalf("creating a session: %d %v", status, body)
	}
	d := websocket.Dialer{Subprotocols: []string{"guacamole"}}
	ws, _, err := d.Dial(g.tunnelURL(body["ticket"].(string)), nil)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { ws.Close() })
	select {
	case c := <-g.conns:
		t.Cleanup(func() { c.Close() })
		return ws, c
	case <-time.After(5 * time.Second):
		t.Fatal("guacd was not contacted")
		return nil, guacdConn{}
	}
}

func (g *gateway) tunnelURL(ticket string) string {
	return "ws" + strings.TrimPrefix(g.URL, "http") + "/api/v1/desktop/tunnel?ticket=" + ticket
}

func readMessage(t *testing.T, ws *websocket.Conn) string {
	t.Helper()
	ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	_, m, err := ws.ReadMessage()
	if err != nil {
		t.Fatal(err)
	}
	return string(m)
}

func TestSessionReachesGuacd(t *testing.T) {
	g := newGateway(t, Options{})
	rdp := rdpServer(t)
	if status, body := g.call(t, "PUT", "/nodes/pc/desktop", `{"address":"`+rdp+`"}`); status != 200 {
		t.Fatalf("setting the address: %d %v", status, body)
	}
	if status, body := g.call(t, "GET", "/nodes/pc/desktop", ""); status != 200 || body["reachable"] != rdp || body["enabled"] != true {
		t.Fatalf("status: %d %v", status, body)
	}

	ws, guacd := g.open(t)
	host, port, _ := net.SplitHostPort(rdp)
	want := map[string]string{
		"VERSION_1_5_0": "VERSION_1_5_0", "hostname": host, "port": port, "username": "samet", "domain": "",
		"password": "gizli, şifre;", "security": "nla", "server-layout": "tr-tr-qwerty", "new-in-this-guacd": "",
	}
	if !maps.Equal(guacd.params, want) {
		t.Errorf("connection parameters:\n got %v\nwant %v", guacd.params, want)
	}
	if !slices.Equal(guacd.size, []string{"1600", "900", "96"}) {
		t.Errorf("size = %v", guacd.size)
	}
	if ws.Subprotocol() != "guacamole" {
		t.Errorf("subprotocol %q", ws.Subprotocol())
	}

	if m := readMessage(t, ws); m != "0.,7.$conn-1;" {
		t.Errorf("first message %q does not open the tunnel", m)
	}
	// Instructions cut by the network arrive whole.
	guacd.Write([]byte("4.sync,1.1;3.pn"))
	time.Sleep(20 * time.Millisecond)
	guacd.Write([]byte("g,1.ş;"))
	got := ""
	for got != "4.sync,1.1;3.png,1.ş;" {
		m := readMessage(t, ws)
		if !strings.HasSuffix(m, ";") {
			t.Fatalf("message with a partial instruction: %q", m)
		}
		got += m
		if len(got) > 100 {
			t.Fatalf("got %q", got)
		}
	}
	// Pings come back and do not reach guacd; everything else does.
	ws.WriteMessage(websocket.TextMessage, []byte("0.,4.ping,1.7;"))
	if m := readMessage(t, ws); m != "0.,4.ping,1.7;" {
		t.Errorf("ping answered with %q", m)
	}
	ws.WriteMessage(websocket.TextMessage, []byte("3.key,2.97,1.1;"))
	if _, el, err := guacd.ir.next(); err != nil || !slices.Equal(el, []string{"key", "97", "1"}) {
		t.Errorf("guacd got %q, %v", el, err)
	}

	// Closing the page ends the connection to Windows.
	ws.Close()
	guacd.SetReadDeadline(time.Now().Add(5 * time.Second))
	if _, _, err := guacd.ir.next(); err != io.EOF {
		t.Errorf("guacd connection after the browser left: %v, want EOF", err)
	}
}

func TestGuacdClosingEndsTheTunnel(t *testing.T) {
	g := newGateway(t, Options{})
	g.nodes.meta["pc"][metaManual] = rdpServer(t)
	ws, guacd := g.open(t)
	readMessage(t, ws)
	guacd.Write(encodeInstruction("error", "Aborted", "769"))
	guacd.Close()
	if m := readMessage(t, ws); !strings.HasPrefix(m, "5.error") {
		t.Errorf("the reason was lost: %q", m)
	}
	ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	_, _, err := ws.ReadMessage()
	if !websocket.IsCloseError(err, websocket.CloseNormalClosure) {
		t.Errorf("close: %v", err)
	}
	deadline := time.Now().Add(5 * time.Second)
	for g.svc.hasSession("pc", "samet") {
		if time.Now().After(deadline) {
			t.Fatal("the session is still listed")
		}
		time.Sleep(5 * time.Millisecond)
	}
}

func TestGuacdDown(t *testing.T) {
	l, _ := net.Listen("tcp", "127.0.0.1:0")
	addr := l.Addr().String()
	l.Close()
	g := newGateway(t, Options{GuacdAddr: addr})
	g.nodes.meta["pc"][metaManual] = rdpServer(t)
	_, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody)
	ws, _, err := websocket.DefaultDialer.Dial(g.tunnelURL(body["ticket"].(string)), nil)
	if err != nil {
		t.Fatal(err)
	}
	defer ws.Close()
	ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	_, _, err = ws.ReadMessage()
	var ce *websocket.CloseError
	if !errors.As(err, &ce) || ce.Text != "519" {
		t.Errorf("close: %v, want Guacamole status 519", err)
	}
}

func TestTicketsWorkOnceAndExpire(t *testing.T) {
	g := newGateway(t, Options{})
	var mu sync.Mutex
	offset := time.Duration(0)
	g.svc.now = func() time.Time { mu.Lock(); defer mu.Unlock(); return time.Now().Add(offset) }
	g.nodes.meta["pc"][metaManual] = rdpServer(t)
	dial := func(ticket string) int {
		ws, res, err := websocket.DefaultDialer.Dial(g.tunnelURL(ticket), nil)
		if err == nil {
			ws.Close()
			return http.StatusSwitchingProtocols
		}
		return res.StatusCode
	}
	_, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody)
	id := body["ticket"].(string)
	if s := dial(id); s != http.StatusSwitchingProtocols {
		t.Fatalf("first use: %d", s)
	}
	if s := dial(id); s != http.StatusForbidden {
		t.Errorf("second use: %d", s)
	}
	if s := dial(""); s != http.StatusForbidden {
		t.Errorf("no ticket: %d", s)
	}
	_, body = g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody)
	mu.Lock()
	offset = ticketTTL
	mu.Unlock()
	if s := dial(body["ticket"].(string)); s != http.StatusForbidden {
		t.Errorf("expired ticket: %d", s)
	}
}

func TestSessionRefusals(t *testing.T) {
	// Nothing listens there, and no listener of this test can be given the port:
	// one just closed can be handed to the next, here the fake guacd.
	const closedAddr = "127.0.0.1:1"
	for name, tc := range map[string]struct {
		opts   Options
		meta   map[string]string
		node   string
		body   string
		status int
		code   string
	}{
		"mode off":      {opts: Options{GuacdAddr: "off"}, status: 503, code: "disabled"},
		"unknown node":  {node: "other", status: 404, code: "node_not_found"},
		"no address":    {status: 409, code: "no_address"},
		"Windows Home":  {meta: map[string]string{metaState: StateUnsupported}, status: 409, code: "unsupported"},
		"not answering": {meta: map[string]string{metaManual: closedAddr}, status: 502, code: "unreachable"},
		"turned off": {meta: map[string]string{metaState: StateOff, metaAddresses: "127.0.0.1",
			metaPort: closedAddr[strings.LastIndex(closedAddr, ":")+1:]}, status: 502, code: "off"},
		"no password": {body: `{"username":"samet"}`, status: 400, code: "bad_request"},
		"not JSON":    {body: `{"password":"gizli"`, status: 400, code: "bad_request"},
	} {
		t.Run(name, func(t *testing.T) {
			g := newGateway(t, tc.opts)
			maps.Copy(g.nodes.meta["pc"], tc.meta)
			node, body := tc.node, tc.body
			if node == "" {
				node = "pc"
			}
			if body == "" {
				body = loginBody
			}
			status, res := g.call(t, "POST", "/nodes/"+node+"/desktop/sessions", body)
			if status != tc.status || res["code"] != tc.code {
				t.Errorf("%d %v, want %d %s", status, res, tc.status, tc.code)
			}
			if b, _ := json.Marshal(res); strings.Contains(string(b), "gizli") {
				t.Errorf("the answer repeats the password: %s", b)
			}
		})
	}
}

func TestReleaseNeedsAPrivateSession(t *testing.T) {
	var g *gateway
	answer := `{"type":"desktop-release-result","ok":true}`
	online := true
	sent := 0
	g = newGateway(t, Options{SendToAgent: func(id string, m []byte) bool {
		if string(m) != `{"type":"desktop-release"}` || id != "pc" {
			t.Errorf("sent %s to %s", m, id)
		}
		sent++
		if online {
			go g.svc.HandleAgentMessage(id, "desktop-release-result", []byte(answer))
		}
		return online
	}})
	g.nodes.meta["pc"][metaManual] = rdpServer(t)

	if status, body := g.call(t, "POST", "/nodes/pc/desktop/release", ""); status != 409 || body["code"] != "no_session" || sent != 0 {
		t.Fatalf("without a session: %d %v, %d messages to the agent", status, body, sent)
	}
	ws, _ := g.open(t)
	readMessage(t, ws)
	if status, body := g.call(t, "POST", "/nodes/pc/desktop/release", ""); status != 200 {
		t.Errorf("with a session: %d %v", status, body)
	}
	req, _ := http.NewRequest("POST", g.URL+"/api/v1/nodes/pc/desktop/release", nil)
	req.Header.Set("X-User", "someone-else")
	res, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	res.Body.Close()
	if res.StatusCode != 409 {
		t.Errorf("another user's session was used: %d", res.StatusCode)
	}
	answer = `{"type":"desktop-release-result","ok":false,"error":"tscon failed"}`
	if status, body := g.call(t, "POST", "/nodes/pc/desktop/release", ""); status != 502 || body["error"] != "tscon failed" {
		t.Errorf("the agent's error: %d %v", status, body)
	}
	online = false
	if status, body := g.call(t, "POST", "/nodes/pc/desktop/release", ""); status != 409 || body["code"] != "agent_offline" {
		t.Errorf("agent offline: %d %v", status, body)
	}
}

func TestAgentReportsItsAddress(t *testing.T) {
	g := newGateway(t, Options{})
	if g.svc.HandleAgentMessage("pc", "offer", []byte(`{}`)) {
		t.Error("took a message that is not its own")
	}
	g.nodes.meta["pc"][metaManual] = "100.1.2.3:3389"
	if !g.svc.HandleAgentMessage("pc", "desktop-info", []byte(`{"type":"desktop-info","state":"on","port":3389,"addresses":["192.168.1.5"]}`)) {
		t.Error("ignored desktop-info")
	}
	meta, _ := g.nodes.Metadata("pc")
	if meta[metaAddresses] != "192.168.1.5" || meta[metaState] != "on" || meta[metaManual] != "100.1.2.3:3389" {
		t.Errorf("metadata %v", meta)
	}
}

func TestSessionEndsWithTheRightToTheComputer(t *testing.T) {
	var mu sync.Mutex
	allowed := true
	g := newGateway(t, Options{May: func(user, node string) bool {
		mu.Lock()
		defer mu.Unlock()
		return allowed && user == "samet" && node == "pc"
	}})
	g.call(t, "PUT", "/nodes/pc/desktop", `{"address":"`+rdpServer(t)+`"}`)
	ws, _ := g.open(t)
	g.svc.Recheck()
	readMessage(t, ws) // still open: guacd's first instruction

	_, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody)
	mu.Lock()
	allowed = false
	mu.Unlock()
	g.svc.Recheck()
	ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	for {
		_, _, err := ws.ReadMessage()
		var netErr net.Error
		if errors.As(err, &netErr) && netErr.Timeout() {
			t.Fatal("the session goes on")
		}
		if err != nil {
			break
		}
	}
	if _, res, err := websocket.DefaultDialer.Dial(g.tunnelURL(body["ticket"].(string)), nil); err == nil || res == nil || res.StatusCode != http.StatusForbidden {
		t.Fatalf("a ticket from before still opens a session: %v", err)
	}
}

// The panel reads the length of the list, so it must not be null.
func TestUnknownAddressIsAnEmptyList(t *testing.T) {
	reported := map[string]string{metaAddresses: "192.168.1.5", metaState: StateOn}
	for name, tc := range map[string]struct {
		meta  map[string]string
		trust bool
	}{
		"nothing reported": {meta: map[string]string{}, trust: true},
		"report not used":  {meta: reported, trust: false},
	} {
		t.Run(name, func(t *testing.T) {
			g := newGateway(t, Options{TrustReported: func(string) bool { return tc.trust }})
			g.nodes.meta["pc"] = tc.meta
			_, body := g.call(t, "GET", "/nodes/pc/desktop", "")
			if list, ok := body["addresses"].([]any); !ok || len(list) != 0 {
				t.Fatalf("addresses = %#v, want []", body["addresses"])
			}
		})
	}
}

func TestAnotherCompanysAgentDoesNotChooseTheAddress(t *testing.T) {
	g := newGateway(t, Options{TrustReported: func(string) bool { return false }})
	host, port, _ := net.SplitHostPort(rdpServer(t))
	g.nodes.meta["pc"] = map[string]string{metaAddresses: host, metaPort: port, metaState: StateOn}
	if status, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody); status != http.StatusConflict || body["code"] != "no_address" {
		t.Fatalf("connected where the agent said: %d %v", status, body)
	}
	if _, body := g.call(t, "GET", "/nodes/pc/desktop", ""); body["reachable"] != "" {
		t.Fatalf("probed where the agent said: %v", body)
	}
	g.call(t, "PUT", "/nodes/pc/desktop", `{"address":"`+net.JoinHostPort(host, port)+`"}`)
	if status, body := g.call(t, "POST", "/nodes/pc/desktop/sessions", loginBody); status != http.StatusCreated {
		t.Fatalf("the address set in the panel: %d %v", status, body)
	}
}

func TestOneUserDoesNotTakeEveryTicket(t *testing.T) {
	s := New(nil, Options{})
	for n := range maxTicketsOf {
		if _, err := s.addTicket(ticket{user: "greedy"}); err != nil {
			t.Fatalf("ticket %d: %v", n, err)
		}
	}
	if _, err := s.addTicket(ticket{user: "greedy"}); !errors.Is(err, errTooManyTickets) {
		t.Errorf("one too many: %v", err)
	}
	if _, err := s.addTicket(ticket{user: "other"}); err != nil {
		t.Errorf("somebody else: %v", err)
	}
}
