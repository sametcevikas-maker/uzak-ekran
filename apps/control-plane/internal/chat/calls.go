package chat

import (
	"context"
	"maps"
	"slices"
	"time"

	"uzek.local/control-plane/internal/auth"
)

const (
	callCheck = 3 * time.Second
	ringFor   = 45 * time.Second
	// joinWithin is how long after answering somebody may take to come in.
	joinWithin = time.Minute
	// aloneFor is how long a call goes on when the other one's connection is lost.
	aloneFor = 20 * time.Second
)

// States of a call.
const (
	Ringing  = "ringing"
	Active   = "active"
	Ended    = "ended"
	Missed   = "missed"   // nobody answered
	Declined = "declined" // everybody who was called said no
	Canceled = "canceled" // the caller gave up first
)

// Call is a call as its message in the conversation tells it.
type Call struct {
	Meeting  string    `json:"meeting"`
	Video    bool      `json:"video"`
	State    string    `json:"state"`
	Answered time.Time `json:"answered,omitzero"`
	Ended    time.Time `json:"ended,omitzero"`
}

func (c Call) open() bool { return c.State == Ringing || c.State == Active }

// liveCall is a call that is ringing or under way. Service.mu guards it.
type liveCall struct {
	message Message // with the call as it is now
	group   bool
	ringing map[string]bool // who it rings for
	// did is what those it no longer rings for did about it: Active or Declined.
	did map[string]string
	// quiet is since when too few people are in it; zero while there are enough.
	quiet time.Time
	// met is set once there were enough.
	met bool
}

// callView is a conversation's call as one of its people sees it; nil without one.
func (s *Service) callView(chat, user string) *callView {
	s.mu.Lock()
	defer s.mu.Unlock()
	l := s.calls[chat]
	if l == nil {
		return nil
	}
	return &callView{
		Meeting: l.message.Call.Meeting, Message: l.message.ID, By: l.message.UserID,
		ByName: s.nameOf(l.message.UserID, l.message.Name), Video: l.message.Call.Video,
		State: l.message.Call.State, Rings: l.ringing[user],
	}
}

// CallOf tells whether a meeting is a call and, if so, of which conversation
// and whether an account may be in it.
func (s *Service) CallOf(meeting, user string) (chat string, isCall, allowed bool) {
	if s == nil {
		return "", false, false
	}
	s.mu.Lock()
	for id, l := range s.calls {
		if l.message.Call.Meeting == meeting {
			chat = id
		}
	}
	s.mu.Unlock()
	if chat == "" {
		return "", false, false
	}
	c, err := s.store.Chat(chat)
	if err != nil {
		return chat, true, false
	}
	_, allowed = c.find(user)
	return chat, true, allowed
}

// call rings the others in a conversation. When there is a call already, u joins that one.
func (s *Service) call(id string, u *auth.User, video bool) (string, error) {
	if s.opts.Meetings == nil {
		return "", errNoCalls
	}
	// Two who call each other at the same moment have to end up in one call.
	s.starting.Lock()
	defer s.starting.Unlock()
	c, _, err := s.mine(id, u)
	if err != nil {
		return "", err
	}
	if meeting, err := s.answer(id, u); err == nil {
		return meeting, nil
	}
	l := &liveCall{group: c.Group, ringing: map[string]bool{}, did: map[string]string{}}
	for _, user := range c.here() {
		if user != u.ID {
			l.ringing[user] = true
		}
	}
	if len(l.ringing) == 0 {
		return "", errAlone
	}
	title := c.Title
	if !c.Group {
		title = u.DisplayName()
	}
	meeting, err := s.opts.Meetings.StartCall(u, title)
	if err != nil {
		return "", err
	}
	l.message = Message{
		ChatID: id, UserID: u.ID, Name: u.DisplayName(), Kind: KindCall,
		Call: &Call{Meeting: meeting, Video: video, State: Ringing}, SentAt: s.now().UTC().Truncate(time.Millisecond),
	}
	if l.message.ID, err = s.store.AddMessage(l.message); err != nil {
		s.close(meeting)
		return "", err
	}
	m, called := l.message, slices.Collect(maps.Keys(l.ringing))
	s.mu.Lock()
	s.calls[id] = l
	s.mu.Unlock()
	if err := s.store.SetRead(id, u.ID, m.ID); err != nil {
		s.opts.Log.Warnw("Read position not saved", "chat", id, "error", err)
	}
	s.show(id, &m)
	if s.opts.Push != nil {
		go s.ringDevices(l, m, called)
	}
	return meeting, nil
}

// answer stops the ringing for u and returns where the call is.
func (s *Service) answer(id string, u *auth.User) (string, error) {
	if _, _, err := s.mine(id, u); err != nil {
		return "", err
	}
	s.mu.Lock()
	l := s.calls[id]
	if l == nil {
		s.mu.Unlock()
		return "", errNoCall
	}
	meeting := l.message.Call.Meeting
	rang := l.ringing[u.ID]
	if rang {
		delete(l.ringing, u.ID)
		l.did[u.ID] = Active
	}
	var changed *Message
	if u.ID != l.message.UserID && l.message.Call.State == Ringing {
		changed = l.change(func(c *Call) { c.State, c.Answered = Active, s.now().UTC() })
		l.quiet = time.Time{}
	}
	s.mu.Unlock()
	if changed != nil {
		if err := s.store.UpdateMessage(*changed); err != nil {
			return "", err
		}
	}
	if rang || changed != nil {
		s.show(id, changed)
	}
	return meeting, nil
}

// change replaces the call in the message, so that copies handed out before stay as they were.
func (l *liveCall) change(set func(*Call)) *Message {
	c := *l.message.Call
	set(&c)
	l.message.Call = &c
	m := l.message
	return &m
}

// decline stops the ringing for u, and the call when that was the last one it rang for.
func (s *Service) decline(id string, u *auth.User) error {
	if _, _, err := s.mine(id, u); err != nil {
		return err
	}
	s.stopRinging(id, u.ID, Declined)
	return nil
}

// stopRinging takes somebody off a call that rings for them.
func (s *Service) stopRinging(id, user, state string) {
	s.mu.Lock()
	l := s.calls[id]
	if l == nil || !l.ringing[user] {
		s.mu.Unlock()
		return
	}
	delete(l.ringing, user)
	l.did[user] = state
	over := len(l.ringing) == 0 && l.message.Call.State == Ringing
	s.mu.Unlock()
	if over {
		s.endCall(id, state)
		return
	}
	s.show(id, nil)
}

// leftCall is for somebody who is no longer in the conversation.
func (s *Service) leftCall(id, user string) {
	s.mu.Lock()
	l := s.calls[id]
	s.mu.Unlock()
	if l == nil {
		return
	}
	if !l.group || l.message.UserID == user {
		s.endCall(id, Ended)
		return
	}
	s.stopRinging(id, user, Missed)
}

// hangUp ends a call: between two for both, in a group for all by who started it.
func (s *Service) hangUp(id string, u *auth.User) error {
	if _, _, err := s.mine(id, u); err != nil {
		return err
	}
	s.mu.Lock()
	l := s.calls[id]
	if l == nil {
		s.mu.Unlock()
		return nil // it ended by itself
	}
	by, group, state := l.message.UserID, l.group, l.message.Call.State
	s.mu.Unlock()
	if group && by != u.ID {
		return errNotYours
	}
	if state == Ringing {
		if by != u.ID {
			return s.decline(id, u)
		}
		s.endCall(id, Canceled)
		return nil
	}
	s.endCall(id, Ended)
	return nil
}

// endCall writes down how a call ended and closes it. A call that was never
// answered did not end but was missed, declined or canceled.
func (s *Service) endCall(id, state string) {
	s.mu.Lock()
	l := s.calls[id]
	if l == nil {
		s.mu.Unlock()
		return
	}
	delete(s.calls, id)
	if l.message.Call.State == Ringing && state == Ended {
		state = Missed
	}
	ended := s.now()
	if !l.quiet.IsZero() && l.message.Call.State == Active {
		ended = l.quiet // when the last one left, not when that was noticed
	}
	m := l.change(func(c *Call) { c.State, c.Ended = state, ended.UTC() })
	s.mu.Unlock()
	if err := s.store.UpdateMessage(*m); err != nil {
		s.opts.Log.Errorw("End of a call not saved", "chat", id, "error", err)
	}
	// The conversation first: whoever is put out then knows why.
	s.show(id, m)
	s.close(m.Call.Meeting)
}

func (s *Service) close(meeting string) {
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	if err := s.opts.Meetings.EndCall(ctx, meeting); err != nil {
		s.opts.Log.Warnw("Call not closed", "meeting", meeting, "error", err)
	}
}

// resumeCalls takes up calls that were under way when the control plane stopped.
func (s *Service) resumeCalls() error {
	open, err := s.store.OpenCalls()
	if err != nil {
		return err
	}
	for _, m := range open {
		c, err := s.store.Chat(m.ChatID)
		if err != nil {
			return err
		}
		l := &liveCall{message: m, group: c.Group, ringing: map[string]bool{}, did: map[string]string{}, met: m.Call.State == Active}
		s.calls[c.ID] = l
		if s.opts.Meetings == nil {
			delete(s.calls, c.ID)
			m = *l.change(func(c *Call) { c.State, c.Ended = Ended, s.now().UTC() })
			if err := s.store.UpdateMessage(m); err != nil {
				return err
			}
			continue
		}
		if m.Call.State == Ringing {
			for _, user := range c.here() {
				if user != m.UserID {
					l.ringing[user] = true
				}
			}
		}
	}
	return nil
}

// checkCalls ends calls that nobody answers or that everybody left.
func (s *Service) checkCalls(ctx context.Context) {
	s.mu.Lock()
	open := make(map[string]string, len(s.calls))
	for id, l := range s.calls {
		open[id] = l.message.Call.Meeting
	}
	s.mu.Unlock()
	for id, meeting := range open {
		ask, cancel := context.WithTimeout(ctx, 5*time.Second)
		present, err := s.opts.Meetings.Present(ask, meeting)
		cancel()
		if err != nil {
			continue // the media server does not answer; that alone ends no call
		}
		if state, over := s.look(id, len(present)); over {
			s.endCall(id, state)
		}
	}
}

// look decides whether a call with this many people in it goes on.
func (s *Service) look(id string, people int) (state string, over bool) {
	s.mu.Lock()
	l := s.calls[id]
	if l == nil {
		s.mu.Unlock()
		return "", false
	}
	now := s.now()
	c := l.message.Call
	rung := now.Sub(l.message.SentAt) > ringFor
	if c.State == Ringing {
		s.mu.Unlock()
		return Missed, rung
	}
	defer func() {
		// Somebody else answered; for the rest it does not ring for ever.
		quiet := rung && len(l.ringing) > 0
		if quiet {
			l.ringing = map[string]bool{}
		}
		s.mu.Unlock()
		if quiet && !over {
			s.show(id, nil)
		}
	}()

	enough := 2
	if l.group {
		enough = 1
	}
	if people >= enough {
		l.met, l.quiet = true, time.Time{}
		return "", false
	}
	if !l.met && now.Sub(c.Answered) < joinWithin {
		return "", false
	}
	if l.quiet.IsZero() {
		l.quiet = now
		return "", false
	}
	return Ended, now.Sub(l.quiet) > aloneFor
}
