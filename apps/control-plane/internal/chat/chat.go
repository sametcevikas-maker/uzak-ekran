// Package chat is the panel's conversations (ADR-011): between two people and
// in groups, with files, who is there now, and calls. What is written stays on
// this server; a call's picture and sound go through a meeting
// (internal/meetings).
package chat

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/links"
)

const (
	maxTitle   = 120  // characters
	maxText    = 8000 // characters
	maxMembers = 100
	maxFiles   = 10 // in one message
	pageSize   = 50 // messages read at a time
)

// Errors that say what is wrong with a request.
var (
	ErrNotFound   = errors.New("no such conversation, message or file")
	errGuest      = errors.New("this account can answer in conversations but not start them")
	errBadRequest = errors.New("bad request")
	errNotYours   = errors.New("only its author, or the person who made the group, may do this")
	errAlone      = errors.New("there is nobody else in this conversation")
	errTooLarge   = errors.New("the file is too large")
	errFull       = errors.New("the server has no room for more files")
	errQuota      = errors.New("the company of this account has no room for more files")
	errNoCalls    = errors.New("calls are not set up on this server")
	errNoCall     = errors.New("the call is over")
)

// Kinds of messages.
const (
	KindText  = "text"  // Text, Files or both
	KindCall  = "call"  // Call
	KindEvent = "event" // Event
)

// Chat is a conversation.
type Chat struct {
	ID    string
	Group bool
	// Title is a group's name. A conversation between two is called after the other.
	Title     string
	CreatedBy string
	CreatedAt time.Time
	Members   []Member
}

// Member is somebody who is, or was, in a conversation.
type Member struct {
	UserID string
	// Name is what the account was called when it came in, for after it is deleted.
	Name string
	// From is the last message from before the person came in: older ones are not theirs to read.
	From int64
	// Read is the last message the person has seen.
	Read int64
	// Gone is set once the person left, was removed, or their account was deleted.
	Gone bool
}

// Message is a line of a conversation.
type Message struct {
	ID        int64
	ChatID    string
	UserID    string
	Name      string // the author's, when it was sent
	Kind      string
	Text      string
	Files     []File
	Call      *Call
	Event     *Event
	SentAt    time.Time
	EditedAt  time.Time
	DeletedAt time.Time
}

// Event is a change to a group.
type Event struct {
	// What is "created", "added", "removed", "left" or "renamed".
	What  string   `json:"what"`
	Names []string `json:"names,omitempty"` // who was added or removed
	Title string   `json:"title,omitempty"` // the new name
}

// Store keeps conversations (internal/store).
type Store interface {
	CreateChat(c Chat) error
	// Chat returns a conversation with everybody who is or was in it; ErrNotFound for an unknown id.
	Chat(id string) (Chat, error)
	// Between returns the conversation of two people; ErrNotFound when they have none.
	Between(a, b string) (Chat, error)
	// ChatsOf lists the conversations a user is in now.
	ChatsOf(user string) ([]Chat, error)
	SetTitle(id, title string) error
	// ChatsWith lists the conversations a user is or was in.
	ChatsWith(user string) ([]Chat, error)
	// DeleteChat deletes a conversation with its messages and what is known of
	// its files. FilesOf lists the latter.
	DeleteChat(id string) error
	FilesOf(chat string) ([]string, error)
	// SetMember adds somebody or brings them back.
	SetMember(chat string, m Member) error
	SetGone(chat, user string) error
	// SetRead moves a member's place forward, never back.
	SetRead(chat, user string, message int64) error

	// AddMessage saves a message, and its files as sent.
	AddMessage(m Message) (int64, error)
	Message(id int64) (Message, error)
	// Messages returns the last ones in (after, before), oldest first. before 0 is no limit.
	Messages(chat string, after, before int64, limit int) ([]Message, error)
	// UpdateMessage saves a message's text, files, call and times.
	UpdateMessage(m Message) error
	// Unread counts what others wrote, and calls missed, after a message.
	Unread(chat, user string, after int64) (int, error)
	// OpenCalls returns the messages of calls that have not ended.
	OpenCalls() ([]Message, error)

	AddFile(f File, chat, user string, at time.Time) error
	// File returns a file and where it is: message is 0 until it is sent.
	File(id string) (f File, chat, user string, message int64, err error)
	DeleteFile(id string) error
	// UnsentFiles lists files uploaded before a time and never sent.
	UnsentFiles(before time.Time) ([]string, error)
	// FilesSize is what all files take, in bytes; FilesSizeOf those in the
	// conversations of some users, whoever sent them.
	FilesSize() (int64, error)
	FilesSizeOf(users []string) (int64, error)
}

// Users is the accounts (auth.UserStore).
type Users interface {
	Get(id string) (*auth.User, bool)
	List() []*auth.User
}

// Meetings is where calls take place (meetings.Service).
type Meetings interface {
	// StartCall opens a meeting that the panel does not list, and returns its id.
	StartCall(by *auth.User, title string) (string, error)
	// Present returns the accounts that are in it now.
	Present(ctx context.Context, id string) (map[string]bool, error)
	// EndCall closes it and deletes every trace.
	EndCall(ctx context.Context, id string) error
}

// Options configures a Service.
type Options struct {
	// Authenticate returns the account an access token belongs to.
	Authenticate func(token string) (userID string, ok bool)
	// FilesDir is where files are kept.
	FilesDir string
	// MaxFile and MaxTotal limit one file and all of them, in bytes.
	MaxFile  int64
	MaxTotal int64
	// Hold makes room for a file of a user, or returns an error when their
	// company may have no more. done is called once the file is saved, or not.
	// Nil: there is no such limit.
	Hold func(user string, size int64) (done func(), err error)
	// Meetings is nil on a server without a media server: there are no calls then.
	Meetings Meetings
	// SecureURL is the panel's https address, where browsers give a microphone. May be empty.
	SecureURL string
	// Push reaches devices on which the panel is closed. Nil: nothing does.
	Push Pusher
	Log  *zap.SugaredLogger
}

// Service is the panel's conversations. A nil *Service is one that is not set up.
type Service struct {
	store Store
	users Users
	opts  Options
	now   func() time.Time
	hub   *hub
	links *links.Signer // to files

	starting sync.Mutex // held while a call is made
	mu       sync.Mutex
	calls    map[string]*liveCall // by conversation
}

// New returns the conversations kept in store. Run its loop with Run.
func New(store Store, users Users, opts Options) (*Service, error) {
	s := &Service{store: store, users: users, opts: opts, now: time.Now, calls: map[string]*liveCall{}}
	var err error
	if s.links, err = links.New(); err != nil {
		return nil, err
	}
	if err := s.openFiles(); err != nil {
		return nil, err
	}
	s.hub = newHub(s.presenceChanged)
	return s, s.resumeCalls()
}

// Run looks after calls and unsent files until ctx is done.
func (s *Service) Run(ctx context.Context) {
	if s == nil {
		return
	}
	calls := time.NewTicker(callCheck)
	defer calls.Stop()
	files := time.NewTicker(time.Hour)
	defer files.Stop()
	s.dropUnsent()
	for {
		select {
		case <-ctx.Done():
			return
		case <-calls.C:
			s.checkCalls(ctx)
		case <-files.C:
			s.dropUnsent()
		}
	}
}

// newID returns an id nobody can guess.
func newID() string {
	b := make([]byte, 12)
	_, _ = rand.Read(b) // does not fail; see crypto/rand
	return hex.EncodeToString(b)
}

// oneLine puts a name a person typed on one line, without control characters.
func oneLine(s string, limit int) (string, bool) {
	s = strings.Join(strings.Fields(strings.Map(func(r rune) rune {
		if r < ' ' || r == 0x7f {
			return ' '
		}
		return r
	}, s)), " ")
	return s, utf8.ValidString(s) && utf8.RuneCountInString(s) <= limit
}

// find returns the member with an account; false when it is not in the conversation now.
func (c Chat) find(user string) (Member, bool) {
	for _, m := range c.Members {
		if m.UserID == user {
			return m, !m.Gone
		}
	}
	return Member{}, false
}

// here lists the accounts in the conversation now.
func (c Chat) here() []string {
	var out []string
	for _, m := range c.Members {
		if !m.Gone {
			out = append(out, m.UserID)
		}
	}
	return out
}

// mine returns a conversation u is in. Not being in it looks like there is none.
func (s *Service) mine(id string, u *auth.User) (Chat, Member, error) {
	c, err := s.store.Chat(id)
	if err != nil {
		return c, Member{}, err
	}
	m, ok := c.find(u.ID)
	if !ok {
		return Chat{}, Member{}, ErrNotFound
	}
	return c, m, nil
}

// others returns the accounts with these ids, each once and without u; false when one is not of u's company.
func (s *Service) others(u *auth.User, ids []string) ([]*auth.User, bool) {
	var out []*auth.User
	seen := map[string]bool{u.ID: true}
	for _, id := range ids {
		if seen[id] {
			continue
		}
		seen[id] = true
		other, ok := s.users.Get(id)
		if !ok || other.Company != u.Company {
			return nil, false
		}
		out = append(out, other)
	}
	return out, true
}

// between returns the conversation of u and another person, making it if they have none.
func (s *Service) between(u *auth.User, id string) (Chat, error) {
	if u.Role == auth.RoleMeeting {
		return Chat{}, errGuest
	}
	people, ok := s.others(u, []string{id})
	if !ok || len(people) != 1 {
		return Chat{}, errBadRequest
	}
	both := []*auth.User{u, people[0]}
	c, err := s.store.Between(u.ID, id)
	if errors.Is(err, ErrNotFound) {
		c = Chat{ID: newID(), CreatedBy: u.ID, CreatedAt: s.now()}
		for _, p := range both {
			c.Members = append(c.Members, Member{UserID: p.ID, Name: p.DisplayName()})
		}
		// The other one hears of it with the first message.
		return c, s.store.CreateChat(c)
	}
	if err != nil {
		return c, err
	}
	// A deleted account that exists again starts afresh: it may be somebody else's now.
	for _, p := range both {
		if _, here := c.find(p.ID); !here {
			if err := s.join(c.ID, p); err != nil {
				return c, err
			}
		}
	}
	return s.store.Chat(c.ID)
}

// join puts somebody into a conversation, from the next message on.
func (s *Service) join(chat string, u *auth.User) error {
	last, err := s.store.Messages(chat, 0, 0, 1)
	if err != nil {
		return err
	}
	m := Member{UserID: u.ID, Name: u.DisplayName()}
	if len(last) > 0 {
		m.From, m.Read = last[0].ID, last[0].ID
	}
	return s.store.SetMember(chat, m)
}

func names(people []*auth.User) []string {
	out := make([]string, len(people))
	for i, p := range people {
		out[i] = p.DisplayName()
	}
	return out
}

func (s *Service) createGroup(u *auth.User, title string, ids []string) (Chat, error) {
	if u.Role == auth.RoleMeeting {
		return Chat{}, errGuest
	}
	title, ok := oneLine(title, maxTitle)
	people, exist := s.others(u, ids)
	if !ok || !exist || title == "" || len(people) == 0 || len(people) >= maxMembers {
		return Chat{}, errBadRequest
	}
	c := Chat{ID: newID(), Group: true, Title: title, CreatedBy: u.ID, CreatedAt: s.now()}
	for _, p := range append([]*auth.User{u}, people...) {
		c.Members = append(c.Members, Member{UserID: p.ID, Name: p.DisplayName()})
	}
	if err := s.store.CreateChat(c); err != nil {
		return c, err
	}
	return c, s.tell(c.ID, u, Event{What: "created", Title: title, Names: names(people)})
}

// group returns a group that u may change: by whom it was made, or any full account in it.
func (s *Service) group(id string, u *auth.User) (Chat, error) {
	c, _, err := s.mine(id, u)
	if err != nil {
		return c, err
	}
	if !c.Group {
		return c, errBadRequest
	}
	if u.Role == auth.RoleMeeting {
		return c, errGuest
	}
	return c, nil
}

func (s *Service) rename(id string, u *auth.User, title string) error {
	c, err := s.group(id, u)
	if err != nil {
		return err
	}
	title, ok := oneLine(title, maxTitle)
	if !ok || title == "" {
		return errBadRequest
	}
	if title == c.Title {
		return nil
	}
	if err := s.store.SetTitle(id, title); err != nil {
		return err
	}
	return s.tell(id, u, Event{What: "renamed", Title: title})
}

func (s *Service) addPeople(id string, u *auth.User, ids []string) error {
	c, err := s.group(id, u)
	if err != nil {
		return err
	}
	people, ok := s.others(u, ids)
	if !ok {
		return errBadRequest
	}
	people = slices.DeleteFunc(people, func(p *auth.User) bool {
		_, here := c.find(p.ID)
		return here
	})
	if len(people) == 0 || len(c.here())+len(people) > maxMembers {
		return errBadRequest
	}
	for _, p := range people {
		if err := s.join(id, p); err != nil {
			return err
		}
	}
	return s.tell(id, u, Event{What: "added", Names: names(people)})
}

// removePerson takes somebody out of a group: themselves, or anybody by the one who made it or an admin.
func (s *Service) removePerson(id string, u *auth.User, user string) error {
	c, _, err := s.mine(id, u)
	if err != nil {
		return err
	}
	m, here := c.find(user)
	if !c.Group || !here {
		return errBadRequest
	}
	event := Event{What: "left"}
	if user != u.ID {
		if c.CreatedBy != u.ID && !u.Manages(u.Company) {
			return errNotYours
		}
		event = Event{What: "removed", Names: []string{s.nameOf(m.UserID, m.Name)}}
	}
	if err := s.store.SetGone(id, user); err != nil {
		return err
	}
	s.hub.send(user, gone{Type: "gone", ChatID: id})
	s.leftCall(id, user)
	return s.tell(id, u, event)
}

// tell writes down a change to a group.
func (s *Service) tell(chat string, by *auth.User, e Event) error {
	_, err := s.post(Message{ChatID: chat, UserID: by.ID, Name: by.DisplayName(), Kind: KindEvent, Event: &e})
	return err
}

// post saves a message and shows it to everybody in the conversation.
func (s *Service) post(m Message) (Message, error) {
	m.SentAt = s.now().UTC().Truncate(time.Millisecond)
	id, err := s.store.AddMessage(m)
	if err != nil {
		return m, err
	}
	m.ID = id
	if err := s.store.SetRead(m.ChatID, m.UserID, m.ID); err != nil {
		return m, err
	}
	s.show(m.ChatID, &m)
	return m, nil
}

// show sends a conversation, and a message in it that is new or changed, to its people.
func (s *Service) show(chat string, m *Message) {
	c, err := s.store.Chat(chat)
	if err != nil {
		s.opts.Log.Warnw("Conversation not sent to its people", "chat", chat, "error", err)
		return
	}
	for _, user := range c.here() {
		if !s.hub.online(user) {
			continue
		}
		view, err := s.viewOf(c, user)
		if err != nil {
			s.opts.Log.Warnw("Conversation not sent", "chat", chat, "user", user, "error", err)
			continue
		}
		update := update{Type: "chat", Chat: view}
		if m != nil {
			line := s.messageView(*m)
			update.Message = &line
		}
		s.hub.send(user, update)
	}
}

// say sends what a person wrote, and files they uploaded for it.
func (s *Service) say(id string, u *auth.User, text string, files []string) (Message, error) {
	c, _, err := s.mine(id, u)
	if err != nil {
		return Message{}, err
	}
	if !c.Group && len(c.here()) < 2 {
		return Message{}, errAlone
	}
	text = strings.TrimSpace(text)
	if (text == "" && len(files) == 0) || !utf8.ValidString(text) || utf8.RuneCountInString(text) > maxText || len(files) > maxFiles {
		return Message{}, errBadRequest
	}
	m := Message{ChatID: id, UserID: u.ID, Name: u.DisplayName(), Kind: KindText, Text: text}
	for _, f := range files {
		file, chat, by, message, err := s.store.File(f)
		if err != nil {
			return Message{}, err
		}
		if chat != id || by != u.ID || message != 0 || slices.ContainsFunc(m.Files, func(o File) bool { return o.ID == f }) {
			return Message{}, errBadRequest
		}
		m.Files = append(m.Files, file)
	}
	m, err = s.post(m)
	if err == nil && s.opts.Push != nil {
		s.tellDevices(m)
	}
	return m, err
}

// written returns a message that u wrote and has not deleted.
func (s *Service) written(id int64, u *auth.User) (Message, error) {
	m, err := s.store.Message(id)
	if err != nil {
		return m, err
	}
	if _, _, err := s.mine(m.ChatID, u); err != nil {
		return m, err
	}
	if m.UserID != u.ID || m.Kind != KindText || !m.DeletedAt.IsZero() {
		return m, errNotYours
	}
	return m, nil
}

func (s *Service) edit(id int64, u *auth.User, text string) (Message, error) {
	m, err := s.written(id, u)
	if err != nil {
		return m, err
	}
	text = strings.TrimSpace(text)
	if (text == "" && len(m.Files) == 0) || !utf8.ValidString(text) || utf8.RuneCountInString(text) > maxText {
		return m, errBadRequest
	}
	if text == m.Text {
		return m, nil
	}
	m.Text, m.EditedAt = text, s.now()
	if err := s.store.UpdateMessage(m); err != nil {
		return m, err
	}
	s.show(m.ChatID, &m)
	return m, nil
}

// unsay empties a message: that there was one stays visible, what it said does not.
func (s *Service) unsay(id int64, u *auth.User) error {
	m, err := s.written(id, u)
	if err != nil {
		return err
	}
	files := m.Files
	m.Text, m.Files, m.DeletedAt = "", nil, s.now()
	if err := s.store.UpdateMessage(m); err != nil {
		return err
	}
	for _, f := range files {
		s.dropFile(f.ID)
	}
	s.show(m.ChatID, &m)
	return nil
}

// messages returns a page of a conversation: the last ones before a message, 0 for the newest.
func (s *Service) messages(id string, u *auth.User, before int64) ([]messageView, bool, error) {
	_, me, err := s.mine(id, u)
	if err != nil {
		return nil, false, err
	}
	found, err := s.store.Messages(id, me.From, before, pageSize+1)
	if err != nil {
		return nil, false, err
	}
	more := len(found) > pageSize
	if more {
		found = found[1:]
	}
	out := make([]messageView, len(found))
	for i, m := range found {
		out[i] = s.messageView(m)
	}
	return out, more, nil
}

func (s *Service) read(id string, u *auth.User, message int64) error {
	_, me, err := s.mine(id, u)
	if err != nil {
		return err
	}
	last, err := s.store.Messages(id, 0, 0, 1)
	if err != nil {
		return err
	}
	if len(last) == 0 || message > last[0].ID {
		return errBadRequest
	}
	if message <= me.Read {
		return nil
	}
	if err := s.store.SetRead(id, u.ID, message); err != nil {
		return err
	}
	s.show(id, nil)
	return nil
}

// AccountRemoved takes a deleted account out of its conversations. What it wrote stays.
func (s *Service) AccountRemoved(user string) {
	if s == nil {
		return
	}
	s.SignOut(user)
	chats, err := s.store.ChatsOf(user)
	for _, c := range chats {
		err = errors.Join(err, s.store.SetGone(c.ID, user))
		s.leftCall(c.ID, user)
		s.show(c.ID, nil)
	}
	if err != nil {
		s.opts.Log.Warnw("Could not take a deleted account out of its conversations", "user", user, "error", err)
	}
}

// Forget deletes the conversations that nobody is left of, with their files,
// after an account was deleted. Nobody could ever read them again. A
// conversation in which somebody is still here stays as it is.
func (s *Service) Forget(user string) {
	if s == nil {
		return
	}
	chats, err := s.store.ChatsWith(user)
	for _, c := range chats {
		if slices.ContainsFunc(c.Members, func(m Member) bool {
			_, known := s.users.Get(m.UserID)
			return known
		}) {
			continue
		}
		files, e := s.store.FilesOf(c.ID)
		for _, id := range files {
			s.dropFile(id)
		}
		err = errors.Join(err, e, s.store.DeleteChat(c.ID))
	}
	if err != nil {
		s.opts.Log.Warnw("Could not delete the conversations of a deleted account", "user", user, "error", err)
	}
}

// SignOut closes the connections of an account's panels. Those that hold a
// valid token connect again.
func (s *Service) SignOut(user string) {
	if s != nil {
		s.hub.close(user)
	}
}

// nameOf is what an account is called now, or was when it was deleted.
func (s *Service) nameOf(user, before string) string {
	if u, ok := s.users.Get(user); ok {
		return u.DisplayName()
	}
	return before
}
