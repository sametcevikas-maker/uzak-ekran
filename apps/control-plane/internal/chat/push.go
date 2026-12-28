package chat

import (
	"fmt"
	"strings"
	"time"
	"unicode/utf8"

	"uzek.local/control-plane/internal/push"
)

// Notifications on devices where the panel is closed or asleep (ADR-020).

const (
	messageFor = 3 * 24 * time.Hour // how long a device that is off still hears of a message
	missedFor  = 24 * time.Hour
	previewMax = 200 // characters
)

// Variables for the tests.
var (
	// readingTime is how long somebody has to read a message in an open panel
	// before their other devices tell of it.
	readingTime = 5 * time.Second
	// ringCheck is how often is looked whether a call still rings.
	ringCheck = 3 * time.Second
	// ringEvery is how often a device tells of a call: every time, it makes its
	// sound only once.
	ringEvery = 15 * time.Second
)

// Pusher sends notifications to devices (push.Service).
type Pusher interface {
	// Key is what browsers subscribe to.
	Key() string
	Devices(user string) []string
	// Send does not wait. A newer notice with the same tag replaces an older one.
	Send(device string, n push.Notice)
}

// notice is a notification about a conversation. A tap on it opens that.
func (s *Service) notice(tag string, c Chat, title, user string) push.Notice {
	return push.Notice{Tag: tag + "-" + c.ID, Title: title, Path: "/?sohbet=" + c.ID, Unread: s.unread(user)}
}

// unread counts what a person has not seen, in all conversations.
func (s *Service) unread(user string) int {
	chats, err := s.store.ChatsOf(user)
	sum := 0
	for _, c := range chats {
		me, _ := c.find(user)
		n, failed := s.store.Unread(c.ID, user, max(me.From, me.Read))
		if failed != nil {
			err = failed
		}
		sum += n
	}
	if err != nil {
		s.opts.Log.Warnw("Could not count unread messages", "user", user, "error", err)
	}
	return sum
}

// tellDevices tells everybody in the conversation but its author of a message.
func (s *Service) tellDevices(m Message) {
	c, err := s.store.Chat(m.ChatID)
	if err != nil {
		s.opts.Log.Warnw("Devices not told of a message", "chat", m.ChatID, "error", err)
		return
	}
	for _, user := range c.here() {
		if user != m.UserID && len(s.opts.Push.Devices(user)) > 0 {
			go s.tellOf(m, user)
		}
	}
}

func (s *Service) tellOf(m Message, user string) {
	asked := time.Now()
	if any, _ := s.hub.here(user, time.Time{}); any {
		time.Sleep(readingTime)
	}
	c, err := s.store.Chat(m.ChatID)
	if err == nil {
		m, err = s.store.Message(m.ID)
	}
	if err != nil {
		s.opts.Log.Warnw("Devices not told of a message", "chat", m.ChatID, "error", err)
		return
	}
	if me, in := c.find(user); !in || me.Read >= m.ID || !m.DeletedAt.IsZero() {
		return
	}
	author := s.nameOf(m.UserID, m.Name)
	n := s.notice("chat", c, author, user)
	n.Body, n.Plain, n.For = preview(m), "Yeni mesaj", messageFor
	if c.Group {
		n.Title, n.Body, n.Plain = c.Title, author+": "+n.Body, author+" yeni mesaj yazdı"
	}
	_, here := s.hub.here(user, asked)
	for _, device := range s.opts.Push.Devices(user) {
		if !here[device] {
			s.opts.Push.Send(device, n)
		}
	}
}

// preview is a message in one line.
func preview(m Message) string {
	if text := strings.Join(strings.Fields(m.Text), " "); utf8.RuneCountInString(text) > previewMax {
		return string([]rune(text)[:previewMax]) + "…"
	} else if text != "" {
		return text
	}
	switch {
	case len(m.Files) > 1:
		return fmt.Sprintf("%d dosya", len(m.Files))
	case len(m.Files) == 1 && strings.HasPrefix(m.Files[0].Type, "image/"):
		return "Fotoğraf"
	case len(m.Files) == 1:
		return "Dosya: " + m.Files[0].Name
	}
	return ""
}

// ringDevices tells the devices of the people a call rings for, again and again
// while it does, and then what became of it.
func (s *Service) ringDevices(l *liveCall, m Message, people []string) {
	c, err := s.store.Chat(m.ChatID)
	if err != nil {
		s.opts.Log.Warnw("Devices not told of a call", "chat", m.ChatID, "error", err)
		return
	}
	started := time.Now()
	told := map[string]time.Time{} // when each device was
	var asked time.Time            // when their pages were last asked whether they are there
	for {
		now := time.Now()
		var still []string
		for _, user := range people {
			s.mu.Lock()
			rings, did := s.calls[m.ChatID] == l && l.ringing[user], l.did[user]
			s.mu.Unlock()
			if rings {
				still = append(still, user)
			}
			var due []string
			_, here := s.hub.here(user, asked)
			for _, device := range s.opts.Push.Devices(user) {
				last, before := told[device]
				again := before && now.Sub(last) >= ringEvery
				if !here[device] && (rings && (!before || again) || !rings && before) {
					due = append(due, device)
				}
			}
			if len(due) == 0 {
				continue
			}
			n := s.callNotice(c, m, user, rings, did)
			if rings {
				n.For = ringFor - now.Sub(started)
			}
			for _, device := range due {
				told[device] = now
				s.opts.Push.Send(device, n)
			}
		}
		if len(still) == 0 {
			return
		}
		people, asked = still, now
		time.Sleep(ringCheck)
	}
}

// callNotice tells somebody that a call rings for them, or what became of it.
func (s *Service) callNotice(c Chat, m Message, user string, rings bool, did string) push.Notice {
	caller := s.nameOf(m.UserID, m.Name)
	n := s.notice("call", c, caller, user)
	if c.Group {
		n.Title = c.Title
	}
	n.For = missedFor
	kind := "sesli"
	if m.Call.Video {
		kind = "görüntülü"
	}
	switch {
	case rings && c.Group:
		n.Body = caller + " " + kind + " arıyor"
	case rings:
		n.Body = strings.ToUpper(kind[:1]) + kind[1:] + " arıyor"
	case did == Active:
		n.Body, n.Silent = "Arama başka bir cihazda yanıtlandı", true
	case did == Declined:
		n.Body, n.Silent = "Arama başka bir cihazda reddedildi", true
	default:
		n.Body = "Cevapsız " + kind + " arama"
	}
	return n
}
