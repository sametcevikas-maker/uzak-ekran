// Package kvm keeps which computers stand beside each other, so that one mouse
// and keyboard move between them (ADR-021).
//
// The agents talk to each other directly. The control plane tells each one who
// its neighbours are, and passes on what they need to find each other.
package kvm

import (
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"slices"
	"strings"
	"sync"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/node"
)

// SignalType is the one signaling message that a computer may send another.
const SignalType = "kvm-signal"

// settingsKey is the settings row with the places. Not a table: an older
// control plane must still open the database.
const settingsKey = "kvm_desks"

// metaScreens is the node metadata key with the screens an agent reported.
const metaScreens = "kvm_screens"

const (
	maxComputers = 32
	maxScreens   = 16
	maxPixels    = 1 << 20
)

// Neighbours are the computers on each side of one, "" for none.
type Neighbours struct {
	Left  string `json:"left,omitempty"`
	Right string `json:"right,omitempty"`
	Up    string `json:"up,omitempty"`
	Down  string `json:"down,omitempty"`
}

func (n *Neighbours) sides() [4]*string { return [4]*string{&n.Left, &n.Right, &n.Up, &n.Down} }

// keep clears the neighbours that ok refuses.
func (n Neighbours) keep(ok func(id string) bool) Neighbours {
	for _, side := range n.sides() {
		if *side != "" && !ok(*side) {
			*side = ""
		}
	}
	return n
}

// place is where a computer stands. X and Y are only for drawing it.
type place struct {
	On bool `json:"on"`
	X  int  `json:"x"`
	Y  int  `json:"y"`
	Neighbours
}

// screen is a monitor, in pixels of the computer's desktop.
type screen struct {
	X       int  `json:"x"`
	Y       int  `json:"y"`
	Width   int  `json:"width"`
	Height  int  `json:"height"`
	Primary bool `json:"primary,omitempty"`
}

// agent is what a connected agent said about itself. Older agents say nothing
// and get no messages.
type agent struct {
	paused bool
	linked []string
}

// Options configures a Service.
type Options struct {
	// Settings saves the places; nil: they last until the server stops.
	Settings auth.SettingsStore
	// SendToAgent delivers a message to a computer's agent; false when it is
	// not connected.
	SendToAgent func(nodeID string, message []byte) bool
	// SameCompany says whether two computers may be neighbours.
	SameCompany func(nodeID, other string) bool
	// Visible says whether whoever asks may use a computer.
	Visible func(c *gin.Context, nodeID string) bool
	Log     *zap.SugaredLogger
}

// Service keeps the places and tells the agents.
type Service struct {
	opts  Options
	nodes *node.Registry

	// telling keeps an agent's messages in order: the last one is how it is now.
	telling sync.Mutex

	mu     sync.Mutex
	places map[string]place // replaced, never changed in place
	agents map[string]agent
}

// New reads the places that were saved. The Service works also with an error,
// without them.
func New(nodes *node.Registry, opts Options) (*Service, error) {
	s := &Service{opts: opts, nodes: nodes, places: map[string]place{}, agents: map[string]agent{}}
	if opts.Settings == nil {
		return s, nil
	}
	raw, found, err := opts.Settings.GetSetting(settingsKey)
	if err == nil && found {
		err = json.Unmarshal([]byte(raw), &s.places)
	}
	if err != nil {
		s.places = map[string]place{}
		return s, fmt.Errorf("how the computers stand: %w", err)
	}
	return s, nil
}

// neighboursLocked are the neighbours of a computer that the mouse can reach
// now: both are switched on and of one company.
func (s *Service) neighboursLocked(id string) Neighbours {
	p, ok := s.places[id]
	if !ok || !p.On {
		return Neighbours{}
	}
	return p.keep(func(other string) bool {
		return other != id && s.places[other].On && s.opts.SameCompany(id, other)
	})
}

// deskLocked lists a computer and all that the mouse can get to from it, in
// either direction. Alone it has no desk.
func (s *Service) deskLocked(id string) []string {
	beside := map[string][]string{}
	for a := range s.places {
		n := s.neighboursLocked(a)
		for _, side := range n.sides() {
			if b := *side; b != "" {
				beside[a] = append(beside[a], b)
				beside[b] = append(beside[b], a)
			}
		}
	}
	if len(beside[id]) == 0 {
		return nil
	}
	desk := []string{id}
	for i := 0; i < len(desk); i++ {
		for _, next := range beside[desk[i]] {
			if !slices.Contains(desk, next) {
				desk = append(desk, next)
			}
		}
	}
	slices.Sort(desk)
	return desk
}

// MaySignal reports whether a computer may send another one a SignalType
// message: they are on one desk now.
func (s *Service) MaySignal(from, to string) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	_, ok := s.agents[from]
	_, ok2 := s.agents[to]
	return ok && ok2 && from != to && slices.Contains(s.deskLocked(from), to)
}

type deskComputer struct {
	ID     string `json:"id"`
	Name   string `json:"name"`
	Online bool   `json:"online"`
	Neighbours
}

// tell sends these computers' agents their desk as it is now.
func (s *Service) tell(ids []string) {
	s.telling.Lock()
	defer s.telling.Unlock()
	for _, id := range ids {
		s.mu.Lock()
		_, connected := s.agents[id]
		computers := []deskComputer{}
		if connected {
			for _, other := range s.deskLocked(id) {
				_, online := s.agents[other]
				computers = append(computers, deskComputer{ID: other, Name: s.name(other), Online: online, Neighbours: s.neighboursLocked(other)})
			}
		}
		s.mu.Unlock()
		if !connected {
			continue
		}
		message, err := json.Marshal(gin.H{"type": "kvm-desk", "payload": gin.H{"self": id, "computers": computers}})
		if err == nil {
			s.opts.SendToAgent(id, message)
		}
	}
}

func (s *Service) name(id string) string {
	if _, hostname, _, _ := s.nodes.Meta(id); hostname != "" {
		return hostname
	}
	return id
}

// HandleAgentMessage takes "kvm-info" from an agent's signaling connection. It
// returns false for every other message, except "join", which it only looks at.
func (s *Service) HandleAgentMessage(nodeID, msgType string, raw []byte) bool {
	switch msgType {
	case "join":
		// A new connection, perhaps of an older agent.
		s.mu.Lock()
		delete(s.agents, nodeID)
		s.mu.Unlock()
		return false
	case "kvm-info":
		var m struct {
			Screens []screen `json:"screens"`
			Paused  bool     `json:"paused"`
			Linked  []string `json:"linked"`
		}
		if err := json.Unmarshal(raw, &m); err != nil {
			s.opts.Log.Warnw("Bad kvm-info message", "nodeID", nodeID, "error", err)
			return true
		}
		if screens := usable(m.Screens); len(screens) > 0 {
			value, _ := json.Marshal(screens)
			if err := s.nodes.UpdateMetadata(nodeID, map[string]string{metaScreens: string(value)}); err != nil {
				s.opts.Log.Warnw("Could not save the computer's screens", "nodeID", nodeID, "error", err)
			}
		}
		s.mu.Lock()
		_, known := s.agents[nodeID]
		s.agents[nodeID] = agent{paused: m.Paused, linked: m.Linked[:min(len(m.Linked), maxComputers)]}
		desk := s.deskLocked(nodeID)
		s.mu.Unlock()
		if !known {
			if desk == nil {
				desk = []string{nodeID} // it learns that it has none
			}
			s.tell(desk)
		}
		return true
	}
	return false
}

// Disconnected is called when the last connection of an agent is gone.
func (s *Service) Disconnected(nodeID string) {
	s.mu.Lock()
	_, known := s.agents[nodeID]
	delete(s.agents, nodeID)
	desk := s.deskLocked(nodeID)
	s.mu.Unlock()
	if known {
		s.tell(desk)
	}
}

// Forget takes a computer off its desk: it was deleted, or is another
// company's now.
func (s *Service) Forget(nodeID string) {
	err := s.change(func(places map[string]place) error {
		delete(places, nodeID)
		return nil
	})
	if err != nil {
		s.opts.Log.Errorw("Could not take a computer off its desk", "nodeID", nodeID, "error", err)
	}
}

// change saves new places and tells the agents of every computer whose desk
// may be another one now.
func (s *Service) change(edit func(places map[string]place) error) error {
	s.mu.Lock()
	next := maps.Clone(s.places)
	if err := edit(next); err != nil {
		s.mu.Unlock()
		return err
	}
	for id, p := range next {
		p.Neighbours = p.keep(func(other string) bool { _, ok := next[other]; return ok })
		next[id] = p
	}
	if maps.Equal(next, s.places) {
		s.mu.Unlock()
		return nil
	}
	if s.opts.Settings != nil {
		raw, err := json.Marshal(next)
		if err == nil {
			err = s.opts.Settings.SetSettings(map[string]string{settingsKey: string(raw)})
		}
		if err != nil {
			s.mu.Unlock()
			return fmt.Errorf("saving how the computers stand: %w", err)
		}
	}
	affected := map[string]bool{}
	note := func() {
		for id := range s.agents {
			if s.deskLocked(id) != nil {
				affected[id] = true
			}
		}
	}
	note()
	s.places = next
	note()
	s.mu.Unlock()
	s.tell(slices.Sorted(maps.Keys(affected)))
	return nil
}

// RegisterRoutes mounts the API on users, a group that only lets panel users in:
//
//	GET /kvm   {on, places, computers}
//	PUT /kvm   {on, places: [{id, x, y, left, right, up, down}]}
//
// Both are about the computers that the caller may use. Saving leaves the
// others where they are.
func (s *Service) RegisterRoutes(users gin.IRoutes) {
	users.GET("/kvm", func(c *gin.Context) { c.JSON(http.StatusOK, s.view(c)) })
	users.PUT("/kvm", s.save)
}

type placeJSON struct {
	ID string `json:"id"`
	X  int    `json:"x"`
	Y  int    `json:"y"`
	Neighbours
}

type computerJSON struct {
	ID string `json:"id"`
	// Ready is whether its agent is connected and new enough.
	Ready  bool `json:"ready"`
	Paused bool `json:"paused"`
	// Linked are the computers that it has a connection to now.
	Linked  []string        `json:"linked"`
	Screens json.RawMessage `json:"screens"`
}

func (s *Service) view(c *gin.Context) gin.H {
	visible := map[string]bool{}
	computers := []computerJSON{}
	for _, n := range s.nodes.List() {
		if !s.opts.Visible(c, n.ID) {
			continue
		}
		visible[n.ID] = true
		computers = append(computers, computerJSON{ID: n.ID, Linked: []string{}, Screens: json.RawMessage("[]")})
	}
	may := func(id string) bool { return visible[id] }

	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range computers {
		pc := &computers[i]
		if a, ok := s.agents[pc.ID]; ok {
			pc.Ready, pc.Paused = true, a.paused
			pc.Linked = append(pc.Linked, slices.DeleteFunc(slices.Clone(a.linked), func(id string) bool { return !visible[id] })...)
		}
		if meta, ok := s.nodes.Metadata(pc.ID); ok && meta[metaScreens] != "" {
			pc.Screens = json.RawMessage(meta[metaScreens])
		}
	}
	on, places := false, []placeJSON{}
	for _, id := range slices.Sorted(maps.Keys(s.places)) {
		if p := s.places[id]; visible[id] {
			on = on || p.On
			places = append(places, placeJSON{ID: id, X: p.X, Y: p.Y, Neighbours: p.keep(may)})
		}
	}
	slices.SortFunc(computers, func(a, b computerJSON) int { return strings.Compare(a.ID, b.ID) })
	return gin.H{"on": on, "places": places, "computers": computers}
}

var (
	errUnknown = errors.New("node not found")
	errBad     = errors.New("invalid places")
	errCompany = errors.New("computers of different companies cannot be neighbours")
)

func (s *Service) save(c *gin.Context) {
	fail := func(status int, code string, err error) {
		c.AbortWithStatusJSON(status, gin.H{"code": code, "error": err.Error()})
	}
	var req struct {
		On     bool        `json:"on"`
		Places []placeJSON `json:"places"`
	}
	if err := c.ShouldBindJSON(&req); err != nil || len(req.Places) > maxComputers {
		fail(http.StatusBadRequest, "bad_request", errBad)
		return
	}
	mine := map[string]bool{}
	for _, n := range s.nodes.List() {
		mine[n.ID] = s.opts.Visible(c, n.ID)
	}
	err := s.change(func(places map[string]place) error {
		for id, p := range places {
			if mine[id] {
				delete(places, id)
				continue
			}
			// Where the caller's computers were is no longer true.
			p.Neighbours = p.keep(func(other string) bool { return !mine[other] })
			places[id] = p
		}
		for _, p := range req.Places {
			if !mine[p.ID] {
				return errUnknown
			}
			if _, twice := places[p.ID]; twice || max(p.X, -p.X, p.Y, -p.Y) > maxPixels {
				return errBad
			}
			places[p.ID] = place{On: req.On, X: p.X, Y: p.Y, Neighbours: p.Neighbours}
		}
		for _, p := range req.Places {
			for _, side := range p.sides() {
				switch other := *side; {
				case other == "":
				case other == p.ID || !mine[other]:
					return errBad
				case !s.opts.SameCompany(p.ID, other):
					return errCompany
				}
			}
		}
		return nil
	})
	switch {
	case errors.Is(err, errUnknown):
		fail(http.StatusNotFound, "node_not_found", err)
	case errors.Is(err, errBad):
		fail(http.StatusBadRequest, "bad_request", err)
	case errors.Is(err, errCompany):
		fail(http.StatusBadRequest, "other_company", err)
	case err != nil:
		s.opts.Log.Errorw("Saving how the computers stand failed", "error", err)
		fail(http.StatusInternalServerError, "storage", errors.New("database error"))
	default:
		c.JSON(http.StatusOK, s.view(c))
	}
}

func usable(all []screen) []screen {
	out := make([]screen, 0, min(len(all), maxScreens))
	for _, m := range all {
		if m.Width > 0 && m.Height > 0 && max(m.Width, m.Height, m.X, -m.X, m.Y, -m.Y) <= maxPixels && len(out) < maxScreens {
			out = append(out, m)
		}
	}
	return out
}
