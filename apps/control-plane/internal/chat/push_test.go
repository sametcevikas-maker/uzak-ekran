package chat_test

import (
	"fmt"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/gorilla/websocket"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/chat"
	"uzek.local/control-plane/internal/push"
)

// phones is internal/push as far as the chat sees it.
type phones struct {
	mu   sync.Mutex
	of   map[string][]string // by account
	sent []string            // "<device>: <title>: <body>"
	all  []push.Notice
}

func (p *phones) Key() string { return "the-key" }
func (p *phones) Devices(user string) []string {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.of[user]
}
func (p *phones) Send(device string, n push.Notice) {
	p.mu.Lock()
	defer p.mu.Unlock()
	line := device + ": " + n.Title + ": " + n.Body
	if n.Plain != "" {
		line += " / " + n.Plain
	}
	p.sent, p.all = append(p.sent, line), append(p.all, n)
}

// take returns what was sent until nothing came for a while, repeats once.
func (p *phones) take() []string {
	time.Sleep(150 * time.Millisecond)
	p.mu.Lock()
	defer p.mu.Unlock()
	out := slices.Compact(p.sent)
	p.sent = nil
	return out
}

func withPhones(t *testing.T) (*api, *phones) {
	t.Helper()
	chat.SetPushTimes(60*time.Millisecond, 20*time.Millisecond, 50*time.Millisecond)
	p := &phones{of: map[string][]string{}}
	a := newAPI(t)
	a.phones = p
	a.start()
	p.of[a.ayse.ID] = []string{"iphone"}
	return a, p
}

func wantSent(t *testing.T, p *phones, want ...string) {
	t.Helper()
	if got := p.take(); !slices.Equal(got, want) {
		t.Fatalf("sent %q, want %q", got, want)
	}
}

func (a *api) end(u *auth.User, id, how string) {
	a.t.Helper()
	status := 204
	if how == "answer" {
		status = 200
	}
	a.want(status, "", u, "POST", "/chats/"+id+"/call/"+how, "")
}

func TestMessagesReachClosedPanels(t *testing.T) {
	a, p := withPhones(t)
	if key := a.want(200, "", a.ayse, "GET", "", "")["push_key"]; key != "the-key" {
		t.Fatalf("the panel gets the key %v", key)
	}
	id := a.between(a.samet, a.ayse)
	a.say(a.samet, id, "Kapı\nşifresi 1234")
	wantSent(t, p, "iphone: samet: Kapı şifresi 1234 / Yeni mesaj")
	if n := p.all[0]; n.Tag != "chat-"+id || n.Path != "/?sohbet="+id || n.Unread != 1 || n.Silent {
		t.Fatalf("sent %+v", n)
	}
	a.say(a.ayse, id, "Tamam") // one's own
	a.say(a.samet, id, strings.Repeat("ğ", 500))
	if got := p.take(); len(got) != 1 || got[0] != "iphone: samet: "+strings.Repeat("ğ", 200)+"… / Yeni mesaj" {
		t.Fatalf("sent %q", got)
	}
	group := a.group(a.samet, "Proje", a.ayse, a.guest)
	a.say(a.guest, group, "Selam")
	wantSent(t, p, "iphone: Proje: Misafir: Selam / Misafir yeni mesaj yazdı")
	a.want(204, "", a.samet, "DELETE", "/chats/"+group+"/people/"+a.ayse.ID, "")
	a.say(a.guest, group, "Ayşe yok")
	wantSent(t, p)
}

func TestOpenPanelsNeedNoNotification(t *testing.T) {
	a, p := withPhones(t)
	p.of[a.ayse.ID] = []string{"iphone", "laptop"}
	id := a.between(a.samet, a.ayse)
	open := func(says string) *panel {
		l := a.panel(a.token(a.ayse))
		l.want("ready")
		if err := l.ws.WriteMessage(websocket.TextMessage, []byte(says)); err != nil {
			t.Fatal(err)
		}
		return l
	}

	// A panel from before, or one behind another window that cannot tell of anything.
	open("pong")
	open(`{"here":false,"device":"laptop"}`)
	a.say(a.samet, id, "bir")
	wantSent(t, p, "iphone: samet: bir / Yeni mesaj", "laptop: samet: bir / Yeni mesaj")

	// A panel that is looked at tells by itself, and gets an answer.
	laptop := open(`{"here":true,"device":"laptop"}`)
	laptop.want("ping")
	var asleep atomic.Bool
	go func() {
		for {
			if m, err := laptop.next(); err != nil {
				return
			} else if m["type"] == "ping" && !asleep.Load() {
				_ = laptop.ws.WriteMessage(websocket.TextMessage, []byte("pong"))
			}
		}
	}()
	a.say(a.samet, id, "iki")
	wantSent(t, p, "iphone: samet: iki / Yeni mesaj")
	// What is read there does not go to the phone.
	message := a.say(a.samet, id, "üç")
	a.want(204, "", a.ayse, "PUT", "/chats/"+id+"/read", fmt.Sprintf(`{"message":%d}`, message))
	wantSent(t, p)
	a.ring(a.samet, id)
	time.Sleep(50 * time.Millisecond)
	a.end(a.samet, id, "end")
	wantSent(t, p, "iphone: samet: Görüntülü arıyor", "iphone: samet: Cevapsız görüntülü arama")
	asleep.Store(true)

	// It says that it is there but does not answer any more: it went to sleep.
	a.say(a.samet, id, "dört")
	wantSent(t, p, "iphone: samet: dört / Yeni mesaj", "laptop: samet: dört / Yeni mesaj")
	a.ring(a.samet, id)
	time.Sleep(70 * time.Millisecond)
	a.end(a.samet, id, "end")
	if got := p.take(); !slices.Contains(got, "laptop: samet: Görüntülü arıyor") {
		t.Fatalf("a computer that sleeps was not told of a call: %q", got)
	}
}

func TestCallsReachClosedPanels(t *testing.T) {
	a, p := withPhones(t)
	id := a.between(a.samet, a.ayse)
	a.ring(a.samet, id)
	time.Sleep(200 * time.Millisecond)
	p.mu.Lock()
	rang := len(p.sent)
	p.mu.Unlock()
	if rang < 3 || rang > 5 {
		t.Fatalf("told %d times in the time for four", rang)
	}
	if n := p.all[0]; n.Tag != "call-"+id || n.For > 45*time.Second || n.For < 40*time.Second {
		t.Fatalf("sent %+v", n)
	}
	a.pass(time.Minute) // nobody answers
	wantSent(t, p, "iphone: samet: Görüntülü arıyor", "iphone: samet: Cevapsız görüntülü arama")
	if n := p.all[len(p.all)-1]; n.Tag != "call-"+id || n.Unread != 1 || n.Silent {
		t.Fatalf("sent %+v", n)
	}

	for how, body := range map[string]string{"answer": "yanıtlandı", "decline": "reddedildi"} {
		a.ring(a.samet, id)
		time.Sleep(30 * time.Millisecond)
		a.end(a.ayse, id, how)
		wantSent(t, p, "iphone: samet: Görüntülü arıyor", "iphone: samet: Arama başka bir cihazda "+body)
		if !p.all[len(p.all)-1].Silent {
			t.Fatal("it makes a sound though the call was taken care of")
		}
		a.end(a.samet, id, "end")
	}

	// In a group it goes on ringing for those who have not answered.
	p.of[a.guest.ID] = []string{"tablet"}
	group := a.group(a.samet, "Proje", a.ayse, a.guest)
	a.ring(a.samet, group)
	a.end(a.guest, group, "answer")
	time.Sleep(30 * time.Millisecond)
	a.end(a.samet, group, "end")
	got := p.take()
	if !slices.Contains(got, "iphone: Proje: samet görüntülü arıyor") || got[len(got)-1] != "iphone: Proje: Cevapsız görüntülü arama" {
		t.Fatalf("sent %q", got)
	}
}
