package chat

import (
	"slices"
	"strings"
	"time"

	"uzek.local/control-plane/internal/auth"
)

// What the panel gets: over HTTP, and through the socket when something changes.

type personView struct {
	ID     string `json:"id"`
	Name   string `json:"name"`
	Email  string `json:"email"`
	Guest  bool   `json:"guest"`
	Online bool   `json:"online"`
}

type memberView struct {
	ID    string `json:"id"`
	Name  string `json:"name"`
	Email string `json:"email"`
	Guest bool   `json:"guest"`
	// Gone is somebody whose account was deleted, in a conversation between two.
	Gone   bool  `json:"gone"`
	Online bool  `json:"online"`
	Read   int64 `json:"read"`
}

type chatView struct {
	ID        string       `json:"id"`
	Group     bool         `json:"group"`
	Title     string       `json:"title"`
	CreatedBy string       `json:"created_by"`
	CreatedAt time.Time    `json:"created_at"`
	Members   []memberView `json:"members"`
	Last      *messageView `json:"last"`
	Unread    int          `json:"unread"`
	Call      *callView    `json:"call"`
}

type messageView struct {
	ID        int64      `json:"id"`
	ChatID    string     `json:"chat_id"`
	UserID    string     `json:"user_id"`
	Name      string     `json:"name"`
	Kind      string     `json:"kind"`
	Text      string     `json:"text"`
	Files     []File     `json:"files,omitempty"`
	Call      *Call      `json:"call,omitempty"`
	Event     *Event     `json:"event,omitempty"`
	SentAt    time.Time  `json:"sent_at"`
	EditedAt  *time.Time `json:"edited_at,omitempty"`
	DeletedAt *time.Time `json:"deleted_at,omitempty"`
}

// callView is a call that is ringing or under way.
type callView struct {
	Meeting string `json:"meeting"`
	Message int64  `json:"message"`
	By      string `json:"by"`
	ByName  string `json:"by_name"`
	Video   bool   `json:"video"`
	State   string `json:"state"`
	// Rings is whether it rings for whoever gets this.
	Rings bool `json:"rings"`
}

// update is a conversation that changed, as one person sees it, with the message that did it.
type update struct {
	Type    string       `json:"type"` // "chat"
	Chat    chatView     `json:"chat"`
	Message *messageView `json:"message,omitempty"`
}

// gone tells somebody that they are no longer in a conversation.
type gone struct {
	Type   string `json:"type"` // "gone"
	ChatID string `json:"chat_id"`
}

// presence is somebody who came or left.
type presence struct {
	Type   string `json:"type"` // "presence"
	UserID string `json:"user_id"`
	Online bool   `json:"online"`
}

// peopleUpdate is the whole list again: an account was added, changed or deleted.
type peopleUpdate struct {
	Type   string       `json:"type"` // "people"
	People []personView `json:"people"`
}

func at(t time.Time) *time.Time {
	if t.IsZero() {
		return nil
	}
	t = t.UTC()
	return &t
}

func (s *Service) messageView(m Message) messageView {
	return messageView{
		ID: m.ID, ChatID: m.ChatID, UserID: m.UserID, Name: s.nameOf(m.UserID, m.Name), Kind: m.Kind, Text: m.Text,
		Files: m.Files, Call: m.Call, Event: m.Event, SentAt: m.SentAt.UTC(), EditedAt: at(m.EditedAt), DeletedAt: at(m.DeletedAt),
	}
}

// viewOf is a conversation as one of its people sees it.
func (s *Service) viewOf(c Chat, user string) (chatView, error) {
	me, _ := c.find(user)
	v := chatView{
		ID: c.ID, Group: c.Group, Title: c.Title, CreatedBy: c.CreatedBy, CreatedAt: c.CreatedAt.UTC(),
		Members: []memberView{}, Call: s.callView(c.ID, user),
	}
	for _, m := range c.Members {
		if m.Gone && c.Group {
			continue
		}
		mv := memberView{ID: m.UserID, Name: s.nameOf(m.UserID, m.Name), Gone: m.Gone, Read: m.Read}
		if u, ok := s.users.Get(m.UserID); ok && !m.Gone {
			mv.Email, mv.Guest, mv.Online = u.Email, u.Role == auth.RoleMeeting, s.hub.online(u.ID)
		}
		v.Members = append(v.Members, mv)
	}
	last, err := s.store.Messages(c.ID, me.From, 0, 1)
	if err != nil {
		return v, err
	}
	if len(last) > 0 {
		line := s.messageView(last[0])
		v.Last = &line
	}
	v.Unread, err = s.store.Unread(c.ID, user, max(me.From, me.Read))
	return v, err
}

// chatsOf lists u's conversations. One nobody wrote in yet is there for whoever opened it.
func (s *Service) chatsOf(u *auth.User) ([]chatView, error) {
	chats, err := s.store.ChatsOf(u.ID)
	if err != nil {
		return nil, err
	}
	out := make([]chatView, 0, len(chats))
	for _, c := range chats {
		v, err := s.viewOf(c, u.ID)
		if err != nil {
			return nil, err
		}
		if v.Last != nil || c.CreatedBy == u.ID {
			out = append(out, v)
		}
	}
	return out, nil
}

// people lists whom u can write to: everybody in the company, or nobody for a guest.
func (s *Service) people(u *auth.User) []personView {
	out := []personView{}
	if u.Role == auth.RoleMeeting {
		return out
	}
	for _, p := range s.users.List() {
		if p.ID != u.ID && p.Company == u.Company {
			out = append(out, personView{ID: p.ID, Name: p.DisplayName(), Email: p.Email, Guest: p.Role == auth.RoleMeeting, Online: s.hub.online(p.ID)})
		}
	}
	slices.SortFunc(out, func(a, b personView) int { return strings.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)) })
	return out
}

// PeopleChanged tells the open panels of a company whom they can write to now.
// It is called after an account was added, changed or deleted.
func (s *Service) PeopleChanged(company string) {
	if s == nil {
		return
	}
	for _, watcher := range s.hub.users() {
		if u, ok := s.users.Get(watcher); ok && u.Company == company {
			s.hub.send(watcher, peopleUpdate{Type: "people", People: s.people(u)})
		}
	}
}

// presenceChanged tells those who can see an account that it came or left:
// full accounts of its company, and guests who share a conversation with it.
func (s *Service) presenceChanged(user string, online bool) {
	changed, ok := s.users.Get(user)
	if !ok {
		return // deleted: its company gets a new list (PeopleChanged)
	}
	var shares map[string]bool // looked up only if a guest is there
	for _, watcher := range s.hub.users() {
		if watcher == user {
			continue
		}
		u, ok := s.users.Get(watcher)
		if !ok || u.Company != changed.Company {
			continue
		}
		if u.Role == auth.RoleMeeting {
			if shares == nil {
				shares = s.sharesWith(user)
			}
			if !shares[watcher] {
				continue
			}
		}
		s.hub.send(watcher, presence{Type: "presence", UserID: user, Online: online})
	}
}

// sharesWith returns everybody in a conversation with an account.
func (s *Service) sharesWith(user string) map[string]bool {
	out := map[string]bool{}
	chats, err := s.store.ChatsOf(user)
	if err != nil {
		s.opts.Log.Warnw("Could not look up conversations", "user", user, "error", err)
	}
	for _, c := range chats {
		for _, id := range c.here() {
			out[id] = true
		}
	}
	return out
}
