// Package agentupdate lets a panel user update a computer's agent (docs/adr/008)
// and download the agent for a new computer.
//
// The control plane only ever tells the agent a version number. The computer
// downloads that release from GitHub by itself and verifies it there.
package agentupdate

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"regexp"
	"strconv"
	"sync"
	"time"
	"unicode/utf8"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
)

// DefaultRepo publishes the agent's releases. guncelle.ps1 on the computers
// downloads from this repository and no other, so it is not a setting.
const DefaultRepo = "sametcevikas-maker/uzak-ekran"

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
	// APIBase replaces https://api.github.com in tests.
	APIBase string
	Now     func() time.Time
	Log     *zap.SugaredLogger
}

// Node metadata keys, also read by the panel.
const (
	metaVersion   = "agent_version"
	metaUpdatable = "agent_updatable"     // "true", or removed
	metaReason    = "agent_update_reason" // why it cannot be updated
	metaState     = "agent_update_state"
	metaTarget    = "agent_update_target"
	metaMessage   = "agent_update_message"
	metaTime      = "agent_update_time" // RFC 3339, when the state last changed
)

// Update states. The server writes "sent", the agent the others.
const (
	stateSent       = "sent"
	stateStarted    = "started"
	stateRefused    = "refused"
	stateDone       = "done"
	stateRolledBack = "rolled_back"
	stateFailed     = "failed"
)

const (
	releaseTTL = 10 * time.Minute
	retryAfter = time.Minute
	// pendingFor is how long an unanswered or running update blocks a new one.
	// guncelle.ps1 takes at most about 12 minutes.
	pendingFor = 15 * time.Minute
	maxMessage = 200
)

var (
	// A version a release can have, and one an agent can report: a package
	// built without a number is 1.0.0.
	releaseVersion = regexp.MustCompile(`^1\.0\.[1-9][0-9]{0,4}$`)
	agentVersion   = regexp.MustCompile(`^1\.0\.(0|[1-9][0-9]{0,4})$`)
)

// Service finds the newest release and passes update requests to agents.
type Service struct {
	opts   Options
	nodes  Nodes
	client *http.Client

	releaseMu sync.Mutex
	latest    Release
	checkAt   time.Time

	stateMu sync.Mutex // one change of a node's update state at a time
}

// New returns a Service.
func New(nodes Nodes, opts Options) *Service {
	if opts.APIBase == "" {
		opts.APIBase = "https://api.github.com"
	}
	if opts.Now == nil {
		opts.Now = time.Now
	}
	if opts.Log == nil {
		opts.Log = zap.NewNop().Sugar()
	}
	return &Service{opts: opts, nodes: nodes, client: &http.Client{Timeout: 10 * time.Second}}
}

// Release is the newest release of the agent.
type Release struct {
	// Version is "" when there is none or GitHub has never answered.
	Version string
	// DownloadURL is where a browser gets the package that is installed by hand,
	// "" for a release from before it was published on its own.
	DownloadURL string
	// DownloadSize is the size of that package in bytes.
	DownloadSize int64
}

// RegisterRoutes mounts the API on users, a group that only lets panel users in,
// and on manage, one for who manages the computer :id.
//
//	GET  /agent-release      {version, download_url, download_size}: the newest
//	                         release, "" when unknown
//	POST /nodes/:id/update   {version}: update that computer's agent to it
func (s *Service) RegisterRoutes(users, manage gin.IRoutes) {
	users.GET("/agent-release", func(c *gin.Context) {
		r := s.Newest(c.Request.Context())
		c.JSON(http.StatusOK, gin.H{"version": r.Version, "download_url": r.DownloadURL, "download_size": r.DownloadSize})
	})
	manage.POST("/nodes/:id/update", s.update)
}

// Latest is the version of the newest agent release, "" when unknown.
func (s *Service) Latest(ctx context.Context) string { return s.Newest(ctx).Version }

// Newest is the newest agent release. GitHub allows 60 requests an hour without
// a token.
func (s *Service) Newest(ctx context.Context) Release {
	s.releaseMu.Lock()
	defer s.releaseMu.Unlock()
	now := s.opts.Now()
	if now.Before(s.checkAt) {
		return s.latest
	}
	// A panel that gives up must not leave a half answer for the next one.
	release, err := s.fetchLatest(context.WithoutCancel(ctx))
	if err != nil {
		s.opts.Log.Warnw("Could not look up the newest agent release", "error", err)
		s.checkAt = now.Add(retryAfter)
		return s.latest
	}
	s.latest, s.checkAt = release, now.Add(releaseTTL)
	return release
}

func (s *Service) fetchLatest(ctx context.Context) (Release, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet,
		s.opts.APIBase+"/repos/"+DefaultRepo+"/releases?per_page=30", nil)
	if err != nil {
		return Release{}, err
	}
	req.Header.Set("Accept", "application/vnd.github+json")
	req.Header.Set("User-Agent", "uzak-ekran-control-plane")
	res, err := s.client.Do(req)
	if err != nil {
		return Release{}, err
	}
	defer res.Body.Close()
	if res.StatusCode != http.StatusOK {
		return Release{}, fmt.Errorf("GitHub answered %s", res.Status)
	}
	var releases []struct {
		Tag        string `json:"tag_name"`
		Draft      bool   `json:"draft"`
		Prerelease bool   `json:"prerelease"`
		Assets     []struct {
			Name string `json:"name"`
			Size int64  `json:"size"`
		} `json:"assets"`
	}
	if err := json.NewDecoder(io.LimitReader(res.Body, 5<<20)).Decode(&releases); err != nil {
		return Release{}, err
	}
	var newest Release
	for _, r := range releases {
		version, ok := cutPrefix(r.Tag, "agent-v")
		if !ok || r.Draft || r.Prerelease || !releaseVersion.MatchString(version) || number(version) <= number(newest.Version) {
			continue
		}
		found := Release{}
		for _, a := range r.Assets {
			switch a.Name {
			case "uzakekran-agent-" + version + ".zip": // what guncelle.ps1 takes
				found.Version = version
			case "UzakEkran-Agent-" + version + "-win-x64.zip":
				found.DownloadURL = "https://github.com/" + DefaultRepo + "/releases/download/" + r.Tag + "/" + a.Name
				found.DownloadSize = a.Size
			}
		}
		if found.Version != "" {
			newest = found
		}
	}
	return newest, nil
}

func cutPrefix(s, prefix string) (string, bool) {
	if len(s) < len(prefix) || s[:len(prefix)] != prefix {
		return "", false
	}
	return s[len(prefix):], true
}

// number is N of "1.0.N", 0 for anything else.
func number(version string) int {
	rest, ok := cutPrefix(version, "1.0.")
	if !ok {
		return 0
	}
	n, err := strconv.Atoi(rest)
	if err != nil {
		return 0
	}
	return n
}

func fail(c *gin.Context, status int, code, msg string) {
	c.AbortWithStatusJSON(status, gin.H{"code": code, "error": msg})
}

func (s *Service) update(c *gin.Context) {
	var req struct {
		Version string `json:"version"`
	}
	if err := c.ShouldBindJSON(&req); err != nil || !releaseVersion.MatchString(req.Version) {
		fail(c, http.StatusBadRequest, "bad_version", "version must look like 1.0.N")
		return
	}
	// Only what the panel was shown as the newest release.
	if latest := s.Latest(c.Request.Context()); req.Version != latest {
		fail(c, http.StatusConflict, "not_latest", "that is not the newest release")
		return
	}

	nodeID := c.Param("id")
	s.stateMu.Lock()
	defer s.stateMu.Unlock()
	meta, ok := s.nodes.Metadata(nodeID)
	if !ok {
		fail(c, http.StatusNotFound, "node_not_found", "node not found")
		return
	}
	switch {
	case meta[metaUpdatable] != "true":
		fail(c, http.StatusConflict, "not_updatable", "this computer's agent cannot update itself")
		return
	case number(req.Version) <= number(meta[metaVersion]):
		fail(c, http.StatusConflict, "not_newer", "this computer already runs that version or a newer one")
		return
	case s.pending(meta):
		fail(c, http.StatusConflict, "update_running", "an update of this computer is running")
		return
	}

	// Saved first: the agent's answer must not be overwritten by "sent".
	s.save(nodeID, s.state(stateSent, req.Version, ""))
	msg, _ := json.Marshal(map[string]string{"type": "update", "version": req.Version})
	if s.opts.SendToAgent == nil || !s.opts.SendToAgent(nodeID, msg) {
		s.save(nodeID, map[string]string{
			metaState: meta[metaState], metaTarget: meta[metaTarget],
			metaMessage: meta[metaMessage], metaTime: meta[metaTime],
		})
		fail(c, http.StatusConflict, "agent_offline", "the agent is not connected")
		return
	}
	s.opts.Log.Infow("Agent update requested", "nodeID", nodeID, "version", req.Version)
	c.JSON(http.StatusAccepted, gin.H{"state": stateSent})
}

func (s *Service) pending(meta map[string]string) bool {
	if meta[metaState] != stateSent && meta[metaState] != stateStarted {
		return false
	}
	since, err := time.Parse(time.RFC3339, meta[metaTime])
	return err == nil && s.opts.Now().Sub(since) < pendingFor
}

func (s *Service) state(state, target, message string) map[string]string {
	return map[string]string{
		metaState: state, metaTarget: target, metaMessage: message,
		metaTime: s.opts.Now().UTC().Format(time.RFC3339),
	}
}

func (s *Service) save(nodeID string, changes map[string]string) {
	if err := s.nodes.UpdateMetadata(nodeID, changes); err != nil {
		s.opts.Log.Warnw("Could not save the agent's update state", "nodeID", nodeID, "error", err)
	}
}

// HandleAgentMessage takes the messages about updates from an agent's
// signaling connection. It returns false for every other message, except
// "join", which it only looks at.
func (s *Service) HandleAgentMessage(nodeID, msgType string, raw []byte) bool {
	switch msgType {
	case "join":
		// An agent from before updates sends no "agent-info" after this: what a
		// newer one had said about this computer no longer holds.
		s.save(nodeID, map[string]string{metaVersion: "", metaUpdatable: "", metaReason: ""})
		return false
	case "agent-info":
		var m struct {
			Version   string `json:"version"`
			Updatable bool   `json:"updatable"`
			Reason    string `json:"reason"`
		}
		if err := json.Unmarshal(raw, &m); err != nil || !agentVersion.MatchString(m.Version) {
			s.opts.Log.Warnw("Bad agent-info message", "nodeID", nodeID, "error", err)
			return true
		}
		updatable := ""
		if m.Updatable {
			updatable = "true"
		}
		s.save(nodeID, map[string]string{metaVersion: m.Version, metaUpdatable: updatable, metaReason: clip(m.Reason)})
		return true
	case "update-status":
		s.status(nodeID, raw)
		return true
	}
	return false
}

func (s *Service) status(nodeID string, raw []byte) {
	var m struct {
		State   string `json:"state"`
		Version string `json:"version"`
		Message string `json:"message"`
	}
	if err := json.Unmarshal(raw, &m); err != nil || (m.Version != "" && !releaseVersion.MatchString(m.Version)) {
		s.opts.Log.Warnw("Bad update-status message", "nodeID", nodeID, "error", err)
		return
	}
	switch m.State {
	case stateStarted, stateRefused, stateDone, stateRolledBack, stateFailed:
	default:
		s.opts.Log.Warnw("Unknown update state", "nodeID", nodeID, "state", m.State)
		return
	}

	s.stateMu.Lock()
	defer s.stateMu.Unlock()
	meta, ok := s.nodes.Metadata(nodeID)
	if !ok {
		return
	}
	target, message := meta[metaTarget], clip(m.Message)
	// The agent repeats the last result on every connect: one of an earlier
	// update says nothing about the one that was asked for since.
	if target != "" && m.Version != "" && m.Version != target {
		return
	}
	if m.Version != "" {
		target = m.Version
	}
	if meta[metaState] == m.State && meta[metaTarget] == target && meta[metaMessage] == message {
		return
	}
	s.opts.Log.Infow("Agent update", "nodeID", nodeID, "state", m.State, "version", target, "message", message)
	s.save(nodeID, s.state(m.State, target, message))
}

// clip keeps an agent's text short enough to store and show.
func clip(s string) string {
	if len(s) <= maxMessage {
		return s
	}
	cut := maxMessage
	for cut > 0 && !utf8.RuneStart(s[cut]) {
		cut--
	}
	return s[:cut]
}
