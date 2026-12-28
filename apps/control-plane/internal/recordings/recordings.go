// Package recordings lets the panel list, watch and delete the session
// recordings on the computers (docs/adr/009).
//
// The recordings stay on the computer they were made on. The control plane
// keeps none: it asks the computer's agent over the signaling connection, and
// the agent posts the answer.
package recordings

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net/http"
	"regexp"
	"sync"
	"time"

	"go.uber.org/zap"
)

// Nodes keeps what the agents report about themselves (the node registry).
type Nodes interface {
	Metadata(nodeID string) (map[string]string, bool)
	UpdateMetadata(nodeID string, changes map[string]string) error
}

// Options configures a Service.
type Options struct {
	// SendToAgent delivers a message to a node's agent; false when it is not
	// connected.
	SendToAgent func(nodeID string, message []byte) bool
	// AnswerTimeout is how long an agent may take to answer.
	AnswerTimeout time.Duration
	// May says whether a panel user may use a computer; nil: always. It is
	// asked at every use of a link.
	May func(userID, nodeID string) bool
	Now func() time.Time
	Log *zap.SugaredLogger
}

// metaRecordings is "true" for a computer whose agent answers questions about
// recordings. The panel reads it too.
const metaRecordings = "recordings"

const (
	maxListBytes = 4 << 20
	// The first block after a jump is small so that the picture comes quickly.
	firstBlock = 256 << 10
	maxBlock   = 2 << 20
	// linkTTL is how long a link outlives its last use. A player that comes
	// back later gets a new one from the panel.
	linkTTL    = 2 * time.Hour
	maxLinks   = 1000
	maxLinksOf = 100 // one user's: they must not use up everybody's
)

var (
	errOffline      = errors.New("the agent is not connected")
	errNoAnswer     = errors.New("the agent did not answer")
	errNotFound     = errors.New("no such recording")
	errAgent        = errors.New("the agent could not do that")
	errTooManyLinks = errors.New("too many recordings are being watched")
)

// Recording describes a recording, as the agent sends it and the panel gets it.
type Recording struct {
	ID         string    `json:"id"`
	StartedAt  time.Time `json:"startedAt"`
	DurationMs int64     `json:"durationMs"`
	SizeBytes  int64     `json:"sizeBytes"`
	Width      int       `json:"width"`
	Height     int       `json:"height"`
	Type       string    `json:"type"`
}

var recordingID = regexp.MustCompile(`^[0-9]{8}-[0-9]{6}(-[0-9]{1,4})?$`)

func (r Recording) valid() bool {
	return recordingID.MatchString(r.ID) && (r.Type == "video/mp4" || r.Type == "video/webm") && r.SizeBytes > 0
}

// question is one the agent has not answered yet.
type question struct {
	nodeID string
	limit  int64
	answer chan answer
}

type answer struct {
	body []byte
	err  error
}

// link is a recording that a player may read without the panel's token, which
// a <video> element cannot send.
type link struct {
	user      string // panel user it was made for
	nodeID    string
	recording Recording
	expires   time.Time
}

// Service asks the agents.
type Service struct {
	opts  Options
	nodes Nodes

	mu        sync.Mutex
	questions map[string]*question
	links     map[string]*link
}

// New returns a Service.
func New(nodes Nodes, opts Options) *Service {
	if opts.AnswerTimeout == 0 {
		opts.AnswerTimeout = 25 * time.Second
	}
	if opts.Now == nil {
		opts.Now = time.Now
	}
	if opts.May == nil {
		opts.May = func(string, string) bool { return true }
	}
	if opts.Log == nil {
		opts.Log = zap.NewNop().Sugar()
	}
	return &Service{opts: opts, nodes: nodes, questions: make(map[string]*question), links: make(map[string]*link)}
}

func secret() (string, error) {
	b := make([]byte, 32)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	return base64.RawURLEncoding.EncodeToString(b), nil
}

// request is the payload of a "recording-request" message.
type request struct {
	ID        string `json:"id"`
	Op        string `json:"op"` // list, read or delete
	Recording string `json:"recording,omitempty"`
	Offset    int64  `json:"offset"`
	Length    int64  `json:"length"`
}

// ask sends a node's agent a request and waits for the answer, of at most
// limit bytes.
func (s *Service) ask(ctx context.Context, nodeID string, r request, limit int64) ([]byte, error) {
	id, err := secret()
	if err != nil {
		return nil, err
	}
	r.ID = id
	q := &question{nodeID: nodeID, limit: limit, answer: make(chan answer, 1)}
	s.mu.Lock()
	s.questions[id] = q
	s.mu.Unlock()
	defer func() {
		s.mu.Lock()
		delete(s.questions, id)
		s.mu.Unlock()
	}()

	message, err := json.Marshal(map[string]any{"type": "recording-request", "payload": r})
	if err != nil {
		return nil, err
	}
	if s.opts.SendToAgent == nil || !s.opts.SendToAgent(nodeID, message) {
		return nil, errOffline
	}
	timeout := time.NewTimer(s.opts.AnswerTimeout)
	defer timeout.Stop()
	select {
	case a := <-q.answer:
		return a.body, a.err
	case <-timeout.C:
		return nil, errNoAnswer
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}

// take returns the question that node nodeID answers, once.
func (s *Service) take(id, nodeID string) (*question, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	q, ok := s.questions[id]
	if !ok || q.nodeID != nodeID {
		return nil, false
	}
	delete(s.questions, id)
	return q, true
}

func (s *Service) list(ctx context.Context, nodeID string) ([]Recording, error) {
	body, err := s.ask(ctx, nodeID, request{Op: "list"}, maxListBytes)
	if err != nil {
		return nil, err
	}
	var all []Recording
	if err := json.Unmarshal(body, &all); err != nil {
		s.opts.Log.Warnw("Bad list of recordings", "nodeID", nodeID, "error", err)
		return nil, errAgent
	}
	good := make([]Recording, 0, len(all))
	for _, r := range all {
		if r.valid() {
			good = append(good, r)
		}
	}
	return good, nil
}

func (s *Service) addLink(user, nodeID string, r Recording) (string, error) {
	id, err := secret()
	if err != nil {
		return "", err
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	now, of := s.opts.Now(), 0
	for id, l := range s.links {
		if !now.Before(l.expires) {
			delete(s.links, id)
		} else if l.user == user {
			of++
		}
	}
	if len(s.links) >= maxLinks || of >= maxLinksOf {
		return "", errTooManyLinks
	}
	s.links[id] = &link{user: user, nodeID: nodeID, recording: r, expires: now.Add(linkTTL)}
	return id, nil
}

// useLink finds a link and keeps it alive.
func (s *Service) useLink(id string) (link, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	l, ok := s.links[id]
	now := s.opts.Now()
	if !ok || !now.Before(l.expires) || !s.opts.May(l.user, l.nodeID) {
		delete(s.links, id)
		return link{}, false
	}
	l.expires = now.Add(linkTTL)
	return *l, true
}

// dropLinks forgets the links to a deleted recording.
func (s *Service) dropLinks(nodeID, recording string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for id, l := range s.links {
		if l.nodeID == nodeID && l.recording.ID == recording {
			delete(s.links, id)
		}
	}
}

// HandleAgentMessage takes the messages about recordings from an agent's
// signaling connection. It returns false for every other message, except
// "join", which it only looks at.
func (s *Service) HandleAgentMessage(nodeID, msgType string, _ []byte) bool {
	switch msgType {
	case "join":
		// An agent from before recordings sends no "recording-info" after this.
		s.save(nodeID, "")
		return false
	case "recording-info":
		s.save(nodeID, "true")
		return true
	}
	return false
}

func (s *Service) save(nodeID, value string) {
	if err := s.nodes.UpdateMetadata(nodeID, map[string]string{metaRecordings: value}); err != nil {
		s.opts.Log.Warnw("Could not save whether the agent records", "nodeID", nodeID, "error", err)
	}
}

// status is how an error of this package looks in a response.
func status(err error) (int, string) {
	switch {
	case errors.Is(err, errOffline):
		return http.StatusConflict, "agent_offline"
	case errors.Is(err, errNoAnswer):
		return http.StatusGatewayTimeout, "agent_timeout"
	case errors.Is(err, errNotFound):
		return http.StatusNotFound, "recording_not_found"
	case errors.Is(err, errTooManyLinks):
		return http.StatusServiceUnavailable, "too_many_links"
	}
	return http.StatusBadGateway, "agent_failed"
}
