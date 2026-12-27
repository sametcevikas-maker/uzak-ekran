package meetings

import (
	"bytes"
	"crypto/rand"
	"encoding/base64"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/calendar"
)

// Calendar keeps when planned meetings take place (internal/store). What it
// does not know is a meeting from before there was one, or one started at once.
type Calendar interface {
	Plans() (map[string]calendar.Plan, error)
	SetPlan(meeting string, p calendar.Plan) error
	DeletePlan(meeting string) error
	// Feed returns the secret in the address of a user's calendar; "" for none.
	Feed(user string) (string, error)
	// SetFeed sets it, or with "" makes the address useless.
	SetFeed(user, token string) error
	// FeedOf returns whose calendar a secret opens, or ErrNoFeed.
	FeedOf(token string) (string, error)
}

const (
	// allMeetings is how many meetings of a person the calendar looks through.
	allMeetings = 5000
	// maxRange is what the panel asks for at once at most: a month with the
	// weeks it is in, and then some.
	maxRange = 62 * 24 * time.Hour
	// feedPast is how far back a phone's calendar goes.
	feedPast = 90 * 24 * time.Hour
	// doorOpens is how long before the next time somebody who was put out of
	// a meeting that repeats is let in again.
	doorOpens = 15 * time.Minute
	feedName  = "Uzak Ekran toplantıları"
)

// plan is when a meeting is held; false for one that was not planned.
func (s *Service) plan(m Meeting) (calendar.Plan, bool) {
	s.mu.Lock()
	p, ok := s.plans[m.ID]
	s.mu.Unlock()
	if ok || m.StartsAt.IsZero() {
		return p, ok
	}
	p, err := calendar.Plan{Start: m.StartsAt}.Check()
	return p, err == nil
}

func (s *Service) setPlan(id string, p calendar.Plan) error {
	if err := s.opts.Calendar.SetPlan(id, p); err != nil {
		return err
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	s.plans[id] = p
	return nil
}

func (s *Service) dropPlan(id string) error {
	s.mu.Lock()
	delete(s.plans, id)
	s.mu.Unlock()
	return s.opts.Calendar.DeletePlan(id)
}

// goesOn tells whether a meeting has another time after this one.
func (s *Service) goesOn(m Meeting) bool {
	p, ok := s.plan(m)
	if !ok || p.Repeat == "" {
		return false
	}
	p.Ended = s.now()
	_, more := p.At(s.now())
	return more
}

// planView is a plan as the panel shows and edits it.
type planView struct {
	First   time.Time `json:"first_at"`
	Minutes int       `json:"minutes"`
	Zone    string    `json:"zone"`
	Repeat  string    `json:"repeat"`
	Every   int       `json:"every"`
	Days    []int     `json:"days"`
	Until   string    `json:"until"`
}

func viewPlan(p calendar.Plan) *planView {
	v := &planView{First: p.Start.UTC(), Minutes: p.Minutes, Zone: p.Zone, Repeat: p.Repeat, Every: p.Every, Days: p.Days, Until: p.Until}
	if v.Days == nil {
		v.Days = []int{}
	}
	return v
}

// planRequest is a plan as the panel sends it.
type planRequest struct {
	Title    string    `json:"title"`
	StartsAt time.Time `json:"starts_at"`
	Minutes  int       `json:"minutes"`
	Zone     string    `json:"zone"`
	Repeat   string    `json:"repeat"`
	Every    int       `json:"every"`
	Days     []int     `json:"days"`
	Until    string    `json:"until"`
	Invited  []string  `json:"invited"`
}

func (r planRequest) plan() (calendar.Plan, error) {
	p, err := calendar.Plan{
		Start: r.StartsAt, Minutes: r.Minutes, Zone: r.Zone, Repeat: r.Repeat, Every: r.Every, Days: r.Days, Until: r.Until,
	}.Check()
	if err != nil {
		return p, errBadRequest
	}
	return p, nil
}

// change gives a meeting another name, time or list of people.
func (s *Service) change(m Meeting, u *auth.User, req planRequest) (Meeting, error) {
	if _, isCall, _ := s.callOf(m.ID, u.ID); isCall {
		return m, ErrNotFound
	}
	title, ok := clean(req.Title, maxTitle)
	if !ok || title == "" || !s.invitable(u, req.Invited) {
		return m, errBadRequest
	}
	p, err := req.plan()
	if err != nil {
		return m, err
	}
	old, _ := s.plan(m)
	p.Version = old.Version + 1
	if p.Same(old) { // only its length, end or people changed
		p.Skipped, p.Ended = old.Skipped, old.Ended
	} else if p.Start.Add(time.Duration(p.Minutes) * time.Minute).After(s.now()) {
		m.EndedAt = time.Time{} // it is held again
	}
	m.Title, m.StartsAt = title, p.Start
	if err := s.store.ChangeMeeting(m, append([]string{m.HostID}, req.Invited...)); err != nil {
		return m, err
	}
	return m, s.setPlan(m.ID, p)
}

// invitable tells whether u can invite all of these. Somebody of another
// company comes in with the meeting's address.
func (s *Service) invitable(u *auth.User, users []string) bool {
	return len(users) <= maxInvited && !slices.ContainsFunc(users, func(id string) bool {
		p, ok := s.users.Get(id)
		return !ok || p.Company != u.Company
	})
}

func (s *Service) changeMeeting(c *gin.Context, u *auth.User) error {
	var req planRequest
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	if m, err = s.change(m, u, req); err != nil {
		return err
	}
	s.opts.Log.Infow("Meeting changed", "meeting", m.ID, "by", u.ID)
	c.JSON(http.StatusOK, gin.H{"meeting": s.viewOf(m, u, nil)})
	return nil
}

// skipMeeting calls one time of a meeting that repeats off, or puts it back.
func (s *Service) skipMeeting(c *gin.Context, u *auth.User) error {
	var req struct {
		At      time.Time `json:"at"`
		Skipped bool      `json:"skipped"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	p, ok := s.plan(m)
	if !ok {
		return errBadRequest
	}
	if p, err = p.Skip(req.At, req.Skipped); err != nil {
		return errBadRequest
	}
	if err := s.setPlan(m.ID, p); err != nil {
		return err
	}
	c.Status(http.StatusNoContent)
	return nil
}

// planned lists the planned meetings that u sees, without calls.
func (s *Service) planned(u *auth.User) ([]Meeting, error) {
	mine, err := s.store.MeetingsOf(u.ID, allMeetings)
	return slices.DeleteFunc(mine, func(m Meeting) bool { return m.StartsAt.IsZero() }), err
}

// occurrence is one time that a meeting is held.
type occurrence struct {
	Meeting  string    `json:"meeting_id"`
	StartsAt time.Time `json:"starts_at"`
}

func (s *Service) showCalendar(c *gin.Context, u *auth.User) error {
	from, err1 := time.Parse(time.RFC3339, c.Query("from"))
	to, err2 := time.Parse(time.RFC3339, c.Query("to"))
	if err1 != nil || err2 != nil || !from.Before(to) || to.Sub(from) > maxRange {
		return errBadRequest
	}
	mine, err := s.planned(u)
	if err != nil {
		return err
	}
	rooms, _ := s.live(c.Request.Context())
	found, times := []view{}, []occurrence{}
	for _, m := range mine {
		p, _ := s.plan(m)
		held := p.Between(from, to)
		if len(held) == 0 {
			continue
		}
		found = append(found, s.viewOf(m, u, rooms))
		for _, t := range held {
			times = append(times, occurrence{Meeting: m.ID, StartsAt: t})
		}
	}
	slices.SortStableFunc(times, func(a, b occurrence) int { return a.StartsAt.Compare(b.StartsAt) })
	c.JSON(http.StatusOK, gin.H{"meetings": found, "occurrences": times})
	return nil
}

// event is a meeting for other calendars.
func (s *Service) event(m Meeting, p calendar.Plan) calendar.Event {
	e := calendar.Event{ID: m.ID, Title: m.Title, Host: m.HostName, Plan: p, Changed: m.CreatedAt}
	if s.opts.SecureURL != "" {
		e.Link = strings.TrimSuffix(s.opts.SecureURL, "/") + "/?toplanti=" + m.ID
	}
	return e
}

func (s *Service) linkEvent(c *gin.Context, u *auth.User) error {
	m, err := s.find(c.Param("id"))
	if err != nil {
		return err
	}
	if _, isCall, _ := s.callOf(m.ID, u.ID); isCall || m.StartsAt.IsZero() {
		return ErrNotFound
	}
	c.JSON(http.StatusOK, gin.H{"link": s.links.Link(m.ID, s.now())})
	return nil
}

func sendCalendar(c *gin.Context, name string, events []calendar.Event, now time.Time) error {
	b := &bytes.Buffer{}
	if err := calendar.Write(b, name, events, now); err != nil {
		return err
	}
	c.Header("Cache-Control", "private, no-store")
	c.Header("X-Content-Type-Options", "nosniff")
	c.Data(http.StatusOK, "text/calendar; charset=utf-8", b.Bytes())
	return nil
}

// openEvent answers with one meeting: a phone offers to add it to its calendar.
func (s *Service) openEvent(c *gin.Context) {
	id, ok := s.links.ID(c.Param("link"), s.now())
	if !ok {
		s.fail(c, ErrNotFound)
		return
	}
	m, err := s.find(id)
	if err == nil {
		p, _ := s.plan(m)
		err = sendCalendar(c, m.Title, []calendar.Event{s.event(m, p)}, s.now())
	}
	if err != nil {
		s.fail(c, err)
	}
}

func (s *Service) showFeed(c *gin.Context, u *auth.User) error {
	token, err := s.opts.Calendar.Feed(u.ID)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"token": token})
	return nil
}

// switchFeed makes a new address for u's calendar, in place of an older one,
// or takes it away.
func (s *Service) switchFeed(c *gin.Context, u *auth.User) error {
	var req struct {
		On bool `json:"on"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	token := ""
	if req.On {
		b := make([]byte, 24)
		if _, err := rand.Read(b); err != nil {
			return err
		}
		token = base64.RawURLEncoding.EncodeToString(b)
	}
	if err := s.opts.Calendar.SetFeed(u.ID, token); err != nil {
		return err
	}
	s.opts.Log.Infow("Address of a calendar changed", "user", u.ID, "on", req.On)
	c.JSON(http.StatusOK, gin.H{"token": token})
	return nil
}

// openFeed answers with all meetings of whoever the address belongs to. Phones
// ask for it by themselves every now and then.
func (s *Service) openFeed(c *gin.Context) {
	if err := s.sendFeed(c); err != nil {
		s.fail(c, err)
	}
}

func (s *Service) sendFeed(c *gin.Context) error {
	owner, err := s.opts.Calendar.FeedOf(c.Param("token"))
	if err != nil {
		return err
	}
	u, ok := s.users.Get(owner)
	if !ok {
		return ErrNoFeed
	}
	mine, err := s.planned(u)
	if err != nil {
		return err
	}
	since := s.now().Add(-feedPast)
	events := []calendar.Event{}
	for _, m := range mine {
		p, _ := s.plan(m)
		if last, more := p.At(s.now()); more || last.After(since) {
			events = append(events, s.event(m, p))
		}
	}
	return sendCalendar(c, feedName, events, s.now())
}

// openCalendar reads the plans.
func (s *Service) openCalendar() error {
	if s.opts.Calendar == nil {
		return errors.New("meetings: no calendar")
	}
	plans, err := s.opts.Calendar.Plans()
	if err != nil {
		return fmt.Errorf("calendar of meetings: %w", err)
	}
	s.plans = plans
	return nil
}
