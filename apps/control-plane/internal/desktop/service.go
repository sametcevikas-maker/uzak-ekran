// Package desktop is the gateway to Windows Remote Desktop for the panel's
// private mode (ADR-007): the computer's own screen shows the sign-in screen
// while the panel user works on it, and it can be reached before anyone has
// signed in.
//
// The browser speaks the Guacamole protocol over a WebSocket; the gateway
// passes it on to guacd, which speaks RDP to the computer:
//
//	browser --WebSocket--> control plane --TCP--> guacd --RDP--> Windows
//
// guacd has no authentication of its own, so only the control plane may be
// able to reach it.
package desktop

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net"
	"strconv"
	"strings"
	"sync"
	"time"

	"go.uber.org/zap"
)

// Nodes is what the gateway needs from the node registry.
type Nodes interface {
	// Metadata returns a copy of a node's metadata, false for an unknown node.
	Metadata(nodeID string) (map[string]string, bool)
	// UpdateMetadata sets the given keys; an empty value removes the key.
	UpdateMetadata(nodeID string, changes map[string]string) error
}

// Options configures a Service.
type Options struct {
	// GuacdAddr is guacd's host:port. Empty turns the private mode off.
	GuacdAddr string
	// Security is guacd's "security" parameter. "nla" (the default) proves
	// that the computer knows the password before it is sent.
	Security string
	// KeyboardLayout is guacd's "server-layout" parameter.
	KeyboardLayout string
	// SendToAgent delivers a message to a node's agent; false when it is not
	// connected.
	SendToAgent func(nodeID string, message []byte) bool
	// May says whether a panel user may use a computer; nil: always. It is
	// asked again when a session opens and by Recheck.
	May func(userID, nodeID string) bool
	// TrustReported says whether to connect to the addresses this computer's
	// agent reports; nil: always. The server connects, so whoever controls the
	// agent chooses what the server reaches on its own network.
	TrustReported func(nodeID string) bool
	Log           *zap.SugaredLogger
}

const (
	ticketTTL        = 30 * time.Second
	probeTimeout     = 4 * time.Second
	handshakeTimeout = 15 * time.Second
	releaseTimeout   = 8 * time.Second
	maxTickets       = 64
	maxTicketsOf     = 8 // one user's: they must not use up everybody's
)

var (
	errAgentOffline   = errors.New("the agent is not connected")
	errAgentNoAnswer  = errors.New("the agent did not answer")
	errTooManyTickets = errors.New("too many connections are being set up")
)

// Service hands out private sessions.
type Service struct {
	opts  Options
	nodes Nodes
	dial  dialFunc
	now   func() time.Time

	mu       sync.Mutex
	tickets  map[string]ticket
	active   map[string]map[*session]struct{} // by node ID
	releases map[string]chan releaseResult    // by node ID
}

// ticket is a session that was asked for but not opened yet. It keeps the
// Windows password for the seconds between the two requests, so that it never
// is part of a URL.
type ticket struct {
	nodeID  string
	user    string // panel user
	address string // host:port
	login   login
	info    clientInfo
	expires time.Time
}

type login struct {
	Username, Password, Domain string
}

// session is an open private session.
type session struct {
	user  string
	close func()
}

type releaseResult struct {
	OK    bool   `json:"ok"`
	Error string `json:"error"`
}

// New returns a Service. It works without guacd too: the panel is then told
// that the private mode is off.
func New(nodes Nodes, opts Options) *Service {
	if opts.Security == "" {
		opts.Security = "nla"
	}
	if opts.KeyboardLayout == "" {
		opts.KeyboardLayout = "tr-tr-qwerty"
	}
	if opts.May == nil {
		opts.May = func(string, string) bool { return true }
	}
	if opts.TrustReported == nil {
		opts.TrustReported = func(string) bool { return true }
	}
	if opts.Log == nil {
		opts.Log = zap.NewNop().Sugar()
	}
	return &Service{
		opts:     opts,
		nodes:    nodes,
		dial:     (&net.Dialer{}).DialContext,
		now:      time.Now,
		tickets:  make(map[string]ticket),
		active:   make(map[string]map[*session]struct{}),
		releases: make(map[string]chan releaseResult),
	}
}

// Enabled says whether guacd is configured.
func (s *Service) Enabled() bool { return s.opts.GuacdAddr != "" }

// addTicket stores t and returns the secret that opens it, once.
func (s *Service) addTicket(t ticket) (string, error) {
	secret := make([]byte, 32)
	if _, err := rand.Read(secret); err != nil {
		return "", err
	}
	id := base64.RawURLEncoding.EncodeToString(secret)
	t.expires = s.now().Add(ticketTTL)
	s.mu.Lock()
	defer s.mu.Unlock()
	s.dropExpiredLocked()
	of := 0
	for _, other := range s.tickets {
		if other.user == t.user {
			of++
		}
	}
	if len(s.tickets) >= maxTickets || of >= maxTicketsOf {
		return "", errTooManyTickets
	}
	s.tickets[id] = t
	// A ticket nobody opens must not keep the password in memory.
	time.AfterFunc(ticketTTL+time.Second, func() {
		s.mu.Lock()
		defer s.mu.Unlock()
		s.dropExpiredLocked()
	})
	return id, nil
}

func (s *Service) dropExpiredLocked() {
	now := s.now()
	for id, t := range s.tickets {
		if !now.Before(t.expires) {
			delete(s.tickets, id)
		}
	}
}

func (s *Service) takeTicket(id string) (ticket, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.dropExpiredLocked()
	t, ok := s.tickets[id]
	delete(s.tickets, id)
	return t, ok
}

func (s *Service) addSession(nodeID, user string, close func()) (remove func()) {
	se := &session{user: user, close: close}
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.active[nodeID] == nil {
		s.active[nodeID] = make(map[*session]struct{})
	}
	s.active[nodeID][se] = struct{}{}
	return func() {
		s.mu.Lock()
		defer s.mu.Unlock()
		delete(s.active[nodeID], se)
		if len(s.active[nodeID]) == 0 {
			delete(s.active, nodeID)
		}
	}
}

// Recheck closes the sessions of users who may no longer use the computer.
// Tickets are checked when they are used.
func (s *Service) Recheck() {
	s.end(func(user, nodeID string) bool { return !s.opts.May(user, nodeID) }, "no longer allowed")
}

// SignOut closes a user's sessions, and forgets those about to open.
func (s *Service) SignOut(user string) {
	s.mu.Lock()
	for id, t := range s.tickets {
		if t.user == user {
			delete(s.tickets, id)
		}
	}
	s.mu.Unlock()
	s.end(func(of, _ string) bool { return of == user }, "signed out")
}

// end closes the sessions which picks.
func (s *Service) end(which func(user, nodeID string) bool, why string) {
	type held struct{ user, nodeID string }
	s.mu.Lock()
	open := map[*session]held{}
	for nodeID, sessions := range s.active {
		for se := range sessions {
			open[se] = held{se.user, nodeID}
		}
	}
	s.mu.Unlock()
	for se, h := range open {
		if which(h.user, h.nodeID) {
			s.opts.Log.Infow("Private session ended: "+why, "nodeID", h.nodeID, "user", h.user)
			se.close()
		}
	}
}

// addresses returns where Remote Desktop of a computer may be reached, best
// first.
func (s *Service) addresses(nodeID string, meta map[string]string) []string {
	if meta[metaManual] == "" && !s.opts.TrustReported(nodeID) {
		return nil
	}
	return candidates(meta)
}

// hasSession says whether user has an open private session on nodeID.
func (s *Service) hasSession(nodeID, user string) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	for se := range s.active[nodeID] {
		if se.user == user {
			return true
		}
	}
	return false
}

// connectionParams are guacd's parameters for a session.
func (s *Service) connectionParams(t ticket) (map[string]string, error) {
	host, port, err := net.SplitHostPort(t.address)
	if err != nil {
		return nil, err
	}
	return map[string]string{
		"hostname": host,
		"port":     port,
		"timeout":  strconv.Itoa(int(handshakeTimeout / time.Second)),
		"username": t.login.Username,
		"password": t.login.Password,
		"domain":   t.login.Domain,
		"security": s.opts.Security,
		// Windows signs its RDP certificate itself. With NLA the computer
		// proves that it knows the password, bound to this certificate,
		// before the password is sent.
		"ignore-cert":           "true",
		"client-name":           "Uzak Ekran",
		"server-layout":         s.opts.KeyboardLayout,
		"timezone":              t.info.Timezone,
		"resize-method":         "display-update",
		"enable-font-smoothing": "true",
		"enable-theming":        "true",
		"normalize-clipboard":   "windows",
		// Files go through the normal mode's file transfer.
		"disable-download": "true",
		"disable-upload":   "true",
	}, nil
}

// splitUsername takes DOMAIN\user apart, as Windows' own sign-in does.
func splitUsername(name string) (user, domain string) {
	name = strings.TrimSpace(name)
	if d, u, ok := strings.Cut(name, `\`); ok {
		if d == "." {
			d = "" // this computer
		}
		return u, d
	}
	return name, ""
}

// HandleAgentMessage takes the messages that belong to the private mode from
// an agent's signaling connection. It returns false for every other message.
func (s *Service) HandleAgentMessage(nodeID, msgType string, raw []byte) bool {
	switch msgType {
	case "desktop-info":
		var r Report
		if err := json.Unmarshal(raw, &r); err != nil {
			s.opts.Log.Warnw("Bad desktop-info message", "nodeID", nodeID, "error", err)
			return true
		}
		if err := s.nodes.UpdateMetadata(nodeID, r.metadata()); err != nil {
			s.opts.Log.Warnw("Could not save the Remote Desktop address", "nodeID", nodeID, "error", err)
		}
		return true
	case "desktop-release-result":
		var r releaseResult
		if err := json.Unmarshal(raw, &r); err != nil {
			r = releaseResult{Error: "malformed answer"}
		}
		s.mu.Lock()
		ch := s.releases[nodeID]
		delete(s.releases, nodeID)
		s.mu.Unlock()
		if ch != nil {
			ch <- r // buffered
		}
		return true
	}
	return false
}

// release asks the agent to give its Windows session, which the private
// session is showing, back to the computer's own screen. That ends the
// private session and leaves the computer signed in, as the normal mode needs.
func (s *Service) release(ctx context.Context, nodeID string) error {
	ch := make(chan releaseResult, 1)
	s.mu.Lock()
	s.releases[nodeID] = ch
	s.mu.Unlock()
	defer func() {
		s.mu.Lock()
		if s.releases[nodeID] == ch {
			delete(s.releases, nodeID)
		}
		s.mu.Unlock()
	}()

	msg, _ := json.Marshal(map[string]string{"type": "desktop-release"})
	if s.opts.SendToAgent == nil || !s.opts.SendToAgent(nodeID, msg) {
		return errAgentOffline
	}
	ctx, cancel := context.WithTimeout(ctx, releaseTimeout)
	defer cancel()
	select {
	case r := <-ch:
		if !r.OK {
			if r.Error == "" {
				r.Error = "unknown error"
			}
			return errors.New(r.Error)
		}
		return nil
	case <-ctx.Done():
		return errAgentNoAnswer
	}
}
