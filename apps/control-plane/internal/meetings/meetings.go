// Package meetings is the panel's meetings (ADR-010): who may be in which, the
// chat, and what the host may do. Picture and sound do not pass through here:
// they go through LiveKit, a media server next to the control plane, which lets
// in whoever holds a token signed by this package.
package meetings

import (
	"context"
	"crypto/rand"
	"encoding/json"
	"errors"
	"fmt"
	"math/big"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/calendar"
	"uzek.local/control-plane/internal/links"
)

const (
	maxTitle    = 120  // characters
	maxName     = 60   // characters
	maxText     = 4000 // characters of a chat message
	maxInvited  = 50
	listLimit   = 100 // meetings a person sees
	chatLimit   = 500 // messages somebody who comes in reads
	joinTTL     = 10 * time.Minute
	roomsMaxAge = 2 * time.Second
)

// Errors that say what is wrong with a request.
var (
	ErrNotFound   = errors.New("no such meeting")
	errEnded      = errors.New("the meeting has ended")
	errRemoved    = errors.New("the host removed you from this meeting")
	errDoor       = errors.New("the host lets in who comes from outside: use the link for guests")
	errNotHost    = errors.New("only the host may do this")
	errNotJoined  = errors.New("join the meeting first")
	errGuest      = errors.New("this account can join meetings but not create them")
	errBadRequest = errors.New("bad request")
	errNobody     = errors.New("nobody by that name is in the meeting")
	errMedia      = errors.New("the meeting server does not answer")

	errNoRecordings = errors.New("recordings are not set up on this server")
	errNoRecording  = errors.New("no such recording")
	errRecording    = errors.New("this is still being recorded")
	errDiskFull     = errors.New("the server has no room for a recording")
	errQuota        = errors.New("the company of the host has no room for a recording")

	// ErrNoFeed is an address of a calendar that nobody has (calendar.go).
	ErrNoFeed = errors.New("no such calendar")
)

// Meeting is a meeting, whether planned, under way or over.
type Meeting struct {
	ID        string
	Title     string
	HostID    string
	HostName  string
	CreatedAt time.Time
	StartsAt  time.Time // zero for one started right away; the first time of one that repeats
	EndedAt   time.Time // zero until the host ends it
}

// Message is a line of a meeting's chat.
type Message struct {
	ID     int64     `json:"id"`
	UserID string    `json:"user_id"`
	Name   string    `json:"name"`
	Text   string    `json:"text"`
	SentAt time.Time `json:"sent_at"`
}

// Store keeps meetings and chats (internal/store).
type Store interface {
	// CreateMeeting adds a meeting that its host and the invited see.
	CreateMeeting(m Meeting, invited []string) error
	// Meeting returns ErrNotFound for an unknown id.
	Meeting(id string) (Meeting, error)
	// MeetingsOf lists what a user hosts, is invited to or was in, latest first.
	MeetingsOf(user string, limit int) ([]Meeting, error)
	SetEnded(id string, at time.Time) error
	// ChangeMeeting sets title, start and end, and who sees the meeting.
	ChangeMeeting(m Meeting, people []string) error
	DeleteMeeting(id string) error
	// SetJoined with the zero time: they are not in it any more.
	SetJoined(id, user string, at time.Time) error
	// Uninvite takes a user off the people of a meeting.
	Uninvite(id, user string) error
	HasJoined(id, user string) (bool, error)
	AddMessage(id string, msg Message) (int64, error)
	// People returns who is invited or was in the meeting.
	People(id string) ([]string, error)
	// Messages returns the last ones, oldest first.
	Messages(id string, limit int) ([]Message, error)
}

// Users is the accounts (auth.UserStore).
type Users interface {
	Get(id string) (*auth.User, bool)
	List() []*auth.User
}

// Options configures a Service.
type Options struct {
	// LiveKitURL is where the control plane reaches LiveKit (http://host:7880).
	LiveKitURL string
	// Key and Secret sign tokens; LiveKit is started with the same pair.
	Key    string
	Secret string
	// SecureURL is the panel's https address, for people who opened it over
	// http, where browsers give no camera and no microphone. May be empty.
	SecureURL string
	// RecordingsDir is where recordings are kept; "" turns them off.
	RecordingsDir string
	// QuotaFull tells whether a user's company may record nothing more. Nil:
	// there is no such limit.
	QuotaFull func(user string) bool
	// Operated tells whether a company is one that who runs the server answers
	// for, and not one of somebody who signed up. Nil: there are none.
	Operated func(company string) bool
	Calendar Calendar
	Guests   GuestStore
	Log      *zap.SugaredLogger
}

// Service is the panel's meetings. A nil *Service is one that is not set up.
type Service struct {
	store Store
	users Users
	media *livekit
	opts  Options
	now   func() time.Time
	// archive is the recordings (recordings.go); nil when they are off.
	archive *archive
	// callOf tells the calls of the chat (internal/chat) from meetings; see SetCalls.
	callOf func(meeting, user string) (chat string, isCall, allowed bool)

	links *links.Signer // to a meeting for another calendar

	guests *guests // guests.go

	mu      sync.Mutex
	plans   map[string]calendar.Plan        // by meeting (calendar.go)
	removed map[string]map[string]time.Time // meeting -> users the host removed, until when; zero until it ends
	rooms   map[string]int                  // meeting -> people in it, as of roomsAt
	roomsAt time.Time
}

// New returns the meetings kept in store.
func New(store Store, users Users, opts Options) (*Service, error) {
	media, err := newLiveKit(opts.LiveKitURL, opts.Key, opts.Secret)
	if err != nil {
		return nil, err
	}
	s := &Service{
		store: store, users: users, media: media, opts: opts, now: time.Now,
		callOf:  func(string, string) (string, bool, bool) { return "", false, false },
		removed: map[string]map[string]time.Time{},
	}
	if s.links, err = links.New(); err != nil {
		return nil, err
	}
	if err := s.openCalendar(); err != nil {
		return nil, err
	}
	if s.guests, err = openGuests(opts.Guests); err != nil {
		return nil, err
	}
	if opts.RecordingsDir != "" {
		if err := s.openArchive(opts.RecordingsDir); err != nil {
			return nil, fmt.Errorf("recordings of meetings: %w", err)
		}
	}
	return s, nil
}

// SetCalls gives the way to tell calls from meetings: a call is not listed, and
// only the people of its conversation may be in it. Call it before serving.
func (s *Service) SetCalls(callOf func(meeting, user string) (chat string, isCall, allowed bool)) {
	s.callOf = callOf
}

// StartCall opens a meeting for a call and returns its id. Unlike a meeting,
// an account for meetings only may start one: in a conversation it is in.
func (s *Service) StartCall(by *auth.User, title string) (string, error) {
	id, err := newID()
	if err != nil {
		return "", err
	}
	return id, s.store.CreateMeeting(Meeting{ID: id, Title: title, HostID: by.ID, HostName: by.DisplayName(), CreatedAt: s.now()}, nil)
}

// Present returns the accounts that are in a meeting now.
func (s *Service) Present(ctx context.Context, id string) (map[string]bool, error) {
	people, err := s.media.participants(ctx, id)
	if err != nil && !errors.Is(err, errNobody) {
		return nil, err
	}
	out := map[string]bool{}
	for _, who := range people {
		out[userOf(who)] = true
	}
	return out, nil
}

// EndCall closes a call's meeting and forgets it.
func (s *Service) EndCall(ctx context.Context, id string) error {
	return errors.Join(s.store.DeleteMeeting(id), s.closeRoom(ctx, id))
}

const idLetters = "abcdefghijkmnpqrstuvwxyz" // without l and o, which look like digits

var meetingID = regexp.MustCompile(`^[a-z]{3}-[a-z]{4}-[a-z]{3}$`)

// newID returns an address like "kfm-qzra-xpt". Knowing it is what lets an
// account in, so it is random.
func newID() (string, error) {
	b := make([]byte, 0, 12)
	for i := range 10 {
		if i == 3 || i == 7 {
			b = append(b, '-')
		}
		n, err := rand.Int(rand.Reader, big.NewInt(int64(len(idLetters))))
		if err != nil {
			return "", err
		}
		b = append(b, idLetters[n.Int64()])
	}
	return string(b), nil
}

// clean puts text a person typed on one line, without control characters.
func clean(s string, limit int) (string, bool) {
	s = strings.Join(strings.Fields(strings.Map(func(r rune) rune {
		if r < ' ' || r == 0x7f {
			return ' '
		}
		return r
	}, s)), " ")
	return s, utf8.ValidString(s) && utf8.RuneCountInString(s) <= limit
}

func (s *Service) create(u *auth.User, req planRequest) (Meeting, error) {
	if u.Role == auth.RoleMeeting {
		return Meeting{}, errGuest
	}
	title, ok := clean(req.Title, maxTitle)
	if !ok || !s.invitable(u, req.Invited) {
		return Meeting{}, errBadRequest
	}
	if title == "" {
		title = u.DisplayName() + " ile toplantı"
	}
	planned := !req.StartsAt.IsZero()
	var plan calendar.Plan
	var err error
	if planned {
		if plan, err = req.plan(); err != nil {
			return Meeting{}, err
		}
	}
	id, err := newID()
	if err != nil {
		return Meeting{}, err
	}
	m := Meeting{ID: id, Title: title, HostID: u.ID, HostName: u.DisplayName(), CreatedAt: s.now(), StartsAt: plan.Start}
	if err := s.store.CreateMeeting(m, req.Invited); err != nil || !planned {
		return m, err
	}
	return m, s.setPlan(m.ID, plan)
}

// find returns the meeting with an id from a request.
func (s *Service) find(id string) (Meeting, error) {
	if !meetingID.MatchString(id) {
		return Meeting{}, ErrNotFound
	}
	return s.store.Meeting(id)
}

// hosts tells whether u runs the meeting.
func (s *Service) hosts(m Meeting, u *auth.User) bool { return s.leads(m.HostID, u) }

// leads tells whether u runs what a host set up: the host, or an admin of the
// host's company. What a deleted account leaves is for who runs the server.
func (s *Service) leads(host string, u *auth.User) bool {
	if host == u.ID {
		return true
	}
	h, ok := s.users.Get(host)
	if !ok {
		return u.Operator()
	}
	return h.Company == u.Company && u.Manages(h.Company)
}

// hosted returns the meeting if u runs it.
func (s *Service) hosted(id string, u *auth.User) (Meeting, error) {
	m, err := s.find(id)
	if err == nil && !s.hosts(m, u) {
		err = errNotHost
	}
	return m, err
}

// mayEnter says why a user cannot be in a meeting; nil when they can.
func (s *Service) mayEnter(m Meeting, user string) error {
	if !m.EndedAt.IsZero() {
		return errEnded
	}
	if _, isCall, allowed := s.callOf(m.ID, user); isCall && !allowed {
		return ErrNotFound
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.isOut(m.ID, user) {
		return errRemoved
	}
	return nil
}

// isOut tells whether the host has put a user out; s.mu is held.
func (s *Service) isOut(meeting, user string) bool {
	until, out := s.removed[meeting][user]
	return out && (until.IsZero() || s.now().Before(until))
}

var deviceID = regexp.MustCompile(`^[a-z0-9]{8,32}$`)

// identity names a person's device in a room: one account can be in the same
// meeting from a computer and a phone.
func identity(user, device string) string { return user + ":" + device }

func userOf(identity string) string {
	user, _, _ := strings.Cut(identity, ":")
	return user
}

// about is what the others' panels learn about a person, next to the name the
// person typed: only the server can write it. Everybody in the room gets it, so
// it has nothing that a guest should not know (see showEmails).
type about struct {
	Host bool `json:"host"`
	// Guest: an account for meetings only, or none at all.
	Guest bool `json:"guest"`
	// Link: no account; they came in with a link (guests.go).
	Link bool `json:"link,omitempty"`
}

func mustJSON(v any) string {
	b, err := json.Marshal(v)
	if err != nil {
		panic(err)
	}
	return string(b)
}

// join lets u in under a name and returns what LiveKit lets in.
func (s *Service) join(ctx context.Context, id string, u *auth.User, name, device string) (string, string, error) {
	m, err := s.find(id)
	if err != nil {
		return "", "", err
	}
	name, ok := clean(name, maxName)
	if !ok || !deviceID.MatchString(device) {
		return "", "", errBadRequest
	}
	if name == "" {
		name = u.DisplayName()
	}
	if s.hosts(m, u) && !m.EndedAt.IsZero() {
		// The host comes back: the meeting goes on.
		if err := s.store.SetEnded(m.ID, time.Time{}); err != nil {
			return "", "", err
		}
		m.EndedAt = time.Time{}
	}
	if err := s.mayEnter(m, u.ID); err != nil {
		return "", "", err
	}
	if err := s.passDoor(m, u); err != nil {
		return "", "", err
	}
	if _, err := s.live(ctx); err != nil {
		return "", "", err
	}
	who := identity(u.ID, device)
	token, err := s.media.sign(tokenClaims{
		Name:     name,
		Metadata: mustJSON(about{Host: s.hosts(m, u), Guest: u.Role == auth.RoleMeeting}),
		Video:    grant{Room: m.ID, RoomJoin: true},
	}, who, joinTTL, s.now())
	if err != nil {
		return "", "", err
	}
	s.watchable(m.ID, u.ID, true)
	return token, who, s.store.SetJoined(m.ID, u.ID, s.now())
}

// colleague tells whether u is of the company of a meeting's host.
func (s *Service) colleague(m Meeting, u *auth.User) bool {
	h, ok := s.users.Get(m.HostID)
	return ok && h.Company == u.Company
}

// passDoor keeps out an account of another company while the host lets in each
// guest: anybody can sign up, so it would be a way around that. Who was in the
// meeting before may come back.
func (s *Service) passDoor(m Meeting, u *auth.User) error {
	if s.hosts(m, u) || s.colleague(m, u) || !s.guests.guarded(m.ID) {
		return nil
	}
	in, err := s.store.HasJoined(m.ID, u.ID)
	if err == nil && !in {
		err = errDoor
	}
	return err
}

// live returns how many people are in each room that is open.
func (s *Service) live(ctx context.Context) (map[string]int, error) {
	s.mu.Lock()
	if s.rooms != nil && s.now().Sub(s.roomsAt) < roomsMaxAge {
		defer s.mu.Unlock()
		return s.rooms, nil
	}
	s.mu.Unlock()

	rooms, err := s.media.rooms(ctx)
	if err != nil {
		if ctx.Err() == nil {
			s.opts.Log.Warnw("Meeting server does not answer", "url", s.opts.LiveKitURL, "error", err)
		}
		return nil, errMedia
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	s.rooms, s.roomsAt = rooms, s.now()
	return rooms, nil
}

// say adds a line to the chat and shows it to everybody in the meeting.
func (s *Service) say(ctx context.Context, id string, u *auth.User, name, text string) (Message, error) {
	m, err := s.joined(id, u)
	if err != nil {
		return Message{}, err
	}
	if err := s.mayEnter(m, u.ID); err != nil {
		return Message{}, err
	}
	name, ok := clean(name, maxName)
	if !ok {
		return Message{}, errBadRequest
	}
	if name == "" {
		name = u.DisplayName()
	}
	return s.write(ctx, m, u.ID, name, text)
}

func (s *Service) write(ctx context.Context, m Meeting, user, name, text string) (Message, error) {
	text = strings.TrimSpace(text)
	if text == "" || !utf8.ValidString(text) || utf8.RuneCountInString(text) > maxText {
		return Message{}, errBadRequest
	}
	msg := Message{UserID: user, Name: name, Text: text, SentAt: s.now().UTC().Truncate(time.Millisecond)}
	var err error
	if msg.ID, err = s.store.AddMessage(m.ID, msg); err != nil {
		return Message{}, err
	}
	data, err := json.Marshal(msg)
	if err != nil {
		return Message{}, err
	}
	// It is saved: whoever does not get it now reads it when they come in again.
	if err := s.media.sendData(ctx, m.ID, chatTopic, data); err != nil {
		s.opts.Log.Warnw("Chat message saved but not shown at once", "meeting", m.ID, "error", err)
	}
	return msg, nil
}

// joined returns the meeting if u has been in it: the chat is theirs to read.
func (s *Service) joined(id string, u *auth.User) (Meeting, error) {
	m, err := s.find(id)
	if err != nil {
		return m, err
	}
	in, err := s.store.HasJoined(m.ID, u.ID)
	if err == nil && !in {
		err = errNotJoined
	}
	return m, err
}

// remove puts a person out, with all their devices, until the meeting ends, or
// until the next time of one that repeats.
func (s *Service) remove(ctx context.Context, m Meeting, user string) error {
	if isGuest(user) {
		return s.putOutGuest(ctx, m.ID, user)
	}
	u, known := s.users.Get(user)
	if user == m.HostID || known && s.hosts(m, u) {
		return errNotHost
	}
	var until time.Time
	if p, ok := s.plan(m); ok && p.Repeat != "" {
		// Not one that starts any minute: people are here for that one.
		p.Ended = s.now().Add(doorOpens)
		if next, more := p.At(s.now()); more {
			until = next.Add(-doorOpens)
		}
	}
	s.mu.Lock()
	if s.removed[m.ID] == nil {
		s.removed[m.ID] = map[string]time.Time{}
	}
	s.removed[m.ID][user] = until
	s.mu.Unlock()
	s.watchable(m.ID, user, false)
	// What is written from now on is not theirs to read. A colleague still sees
	// the meeting: they may be invited to its next time.
	var err error
	if known && s.colleague(m, u) {
		err = s.store.SetJoined(m.ID, user, time.Time{})
	} else {
		err = s.store.Uninvite(m.ID, user)
	}
	return errors.Join(err, s.putOut(ctx, m.ID, user))
}

// putOut disconnects a user's devices from a room.
func (s *Service) putOut(ctx context.Context, room, user string) error {
	people, err := s.media.participants(ctx, room)
	if err != nil {
		return err
	}
	found := false
	for _, who := range people {
		if userOf(who) == user {
			found = true
			err = errors.Join(err, s.media.removeParticipant(ctx, room, who))
		}
	}
	if !found {
		return errNobody
	}
	return err
}

// end closes the meeting for everybody. Its chat stays readable. One that
// repeats is over for this time only.
func (s *Service) end(ctx context.Context, m Meeting) error {
	var err error
	if p, ok := s.plan(m); ok && s.goesOn(m) {
		p.Ended = s.now()
		err = s.setPlan(m.ID, p)
	} else {
		err = s.store.SetEnded(m.ID, s.now())
	}
	if err != nil {
		return err
	}
	return s.closeRoom(ctx, m.ID)
}

func (s *Service) closeRoom(ctx context.Context, id string) error {
	s.mu.Lock()
	delete(s.removed, id)
	s.rooms = nil
	s.mu.Unlock()
	if err := s.guests.empty(id); err != nil {
		s.opts.Log.Warnw("Could not forget the guests of a meeting", "meeting", id, "error", err)
	}
	if err := s.media.deleteRoom(ctx, id); err != nil && !errors.Is(err, errNobody) {
		return err
	}
	return nil
}

// AccountRemoved puts a deleted account out of the meetings it is in.
func (s *Service) AccountRemoved(user string) {
	if s == nil {
		return
	}
	if err := s.opts.Calendar.SetFeed(user, ""); err != nil {
		s.opts.Log.Warnw("Could not delete a deleted account's calendar address", "user", user, "error", err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	rooms, err := s.media.rooms(ctx)
	for room := range rooms {
		if e := s.putOut(ctx, room, user); e != nil && !errors.Is(e, errNobody) {
			err = errors.Join(err, e)
		}
	}
	if err != nil {
		s.opts.Log.Warnw("Could not put a deleted account out of its meetings", "user", user, "error", err)
	}
}

// Forget deletes the meetings that nobody is left of after an account was
// deleted: neither who set one up nor anybody invited or joined. Calls are the
// chat's.
func (s *Service) Forget(user string) {
	if s == nil {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	found, err := s.store.MeetingsOf(user, allMeetings)
	for _, m := range found {
		if _, isCall, _ := s.callOf(m.ID, user); isCall {
			continue
		}
		people, e := s.store.People(m.ID)
		if e != nil {
			err = errors.Join(err, e)
			continue
		}
		if slices.ContainsFunc(append(people, m.HostID), func(id string) bool {
			_, known := s.users.Get(id)
			return known
		}) {
			continue
		}
		err = errors.Join(err, s.erase(ctx, m.ID))
	}
	if err != nil {
		s.opts.Log.Warnw("Could not delete the meetings of a deleted account", "user", user, "error", err)
	}
}

// erase deletes a meeting with all that is known of it, and puts out whoever is
// in it.
func (s *Service) erase(ctx context.Context, id string) error {
	if err := s.setLink(id, false, false); err != nil {
		return err
	}
	if err := s.store.DeleteMeeting(id); err != nil {
		return err
	}
	if err := s.dropPlan(id); err != nil {
		s.opts.Log.Warnw("Plan of a deleted meeting not deleted", "meeting", id, "error", err)
	}
	// Nobody gets into the room any more.
	if err := s.closeRoom(ctx, id); err != nil {
		s.opts.Log.Warnw("Room of a deleted meeting not closed", "meeting", id, "error", err)
	}
	return nil
}

// view is a meeting as the panel shows it.
type view struct {
	ID       string    `json:"id"`
	Title    string    `json:"title"`
	HostName string    `json:"host_name"`
	IsHost   bool      `json:"is_host"`
	Created  time.Time `json:"created_at"`
	// Starts is the time that is on or next, or the last one when all are over.
	Starts *time.Time `json:"starts_at"`
	Ended  *time.Time `json:"ended_at"`
	// People is how many devices are in it now; 0 when nobody is.
	People int `json:"people"`
	// Recording is true while it is being recorded.
	Recording bool `json:"recording"`
	// Recordings is how many this person can watch. Only in the list.
	Recordings int `json:"recordings,omitempty"`
	// Plan is missing for a meeting that was started at once.
	Plan *planView `json:"plan,omitempty"`
	// GuestLink is true while people without an account can ask to come in, and
	// Waiting is how many of them do. Only for the host.
	GuestLink bool `json:"guest_link,omitempty"`
	Waiting   int  `json:"waiting,omitempty"`
	// ChatID is the conversation this is a call of; "" for a meeting.
	ChatID string `json:"chat_id,omitempty"`
}

// viewOf shows m to u; nil is somebody without an account.
func (s *Service) viewOf(m Meeting, u *auth.User, rooms map[string]int) view {
	at := func(t time.Time) *time.Time {
		if t.IsZero() {
			return nil
		}
		t = t.UTC()
		return &t
	}
	v := view{
		ID: m.ID, Title: m.Title, HostName: m.HostName, IsHost: u != nil && s.hosts(m, u),
		Created: m.CreatedAt.UTC(), Ended: at(m.EndedAt), People: rooms[m.ID],
		Recording: s.recording(m.ID),
	}
	if v.IsHost {
		if _, v.GuestLink = s.guests.link(m.ID); v.GuestLink {
			v.Waiting = s.guests.at(m.ID, s.now())
		}
	}
	if p, ok := s.plan(m); ok {
		start, _ := p.At(s.now())
		v.Starts, v.Plan = at(start), viewPlan(p)
	}
	return v
}

// when is what the list is sorted by.
func (v view) when() time.Time {
	if v.Starts != nil && v.Starts.After(v.Created) {
		return *v.Starts
	}
	return v.Created
}

// person is somebody who can be invited.
type person struct {
	ID    string `json:"id"`
	Name  string `json:"name"`
	Email string `json:"email"`
}

// people lists the others in u's company.
func (s *Service) people(u *auth.User) []person {
	out := []person{}
	for _, p := range s.users.List() {
		if p.ID != u.ID && p.Company == u.Company {
			out = append(out, person{ID: p.ID, Name: p.DisplayName(), Email: p.Email})
		}
	}
	slices.SortFunc(out, func(a, b person) int { return strings.Compare(a.Name, b.Name) })
	return out
}
