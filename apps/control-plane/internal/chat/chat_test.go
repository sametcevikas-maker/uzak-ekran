package chat_test

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/gorilla/websocket"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/chat"
	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/quota"
	"uzek.local/control-plane/internal/store"
)

func TestMain(m *testing.M) {
	chat.SetAwayAfter(50 * time.Millisecond)
	os.Exit(m.Run())
}

// rooms is internal/meetings as far as the chat sees it.
type rooms struct {
	mu     sync.Mutex
	opened int
	in     map[string]map[string]bool // meeting -> accounts
	down   bool
}

func (r *rooms) StartCall(by *auth.User, title string) (string, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.opened++
	id := fmt.Sprintf("call-%d", r.opened)
	r.in[id] = map[string]bool{}
	return id, nil
}

func (r *rooms) Present(_ context.Context, id string) (map[string]bool, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.down {
		return nil, errors.New("down")
	}
	return r.in[id], nil
}

func (r *rooms) EndCall(_ context.Context, id string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	delete(r.in, id)
	return nil
}

func (r *rooms) set(id string, users ...*auth.User) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.in[id] = map[string]bool{}
	for _, u := range users {
		r.in[id][u.ID] = true
	}
}

func (r *rooms) open() int {
	r.mu.Lock()
	defer r.mu.Unlock()
	return len(r.in)
}

type settings map[string]string

func (s settings) GetSetting(key string) (string, bool, error) { v, ok := s[key]; return v, ok, nil }
func (s settings) SetSetting(key, value string) error          { s[key] = value; return nil }
func (s settings) SetSettings(all map[string]string) error     { maps.Copy(s, all); return nil }

type obj = map[string]any

// api is a control plane with an admin (samet) and two more accounts.
type api struct {
	t      *testing.T
	dir    string
	rooms  *rooms
	phones *phones // nil: no notifications
	users  *auth.UserStore
	tokens *auth.Manager
	chats  *chat.Service
	db     *store.Chats
	router *gin.Engine
	url    string
	clock  time.Time
	mu     sync.Mutex
	held   int // files that are being saved

	samet, ayse, guest *auth.User
}

func newAPI(t *testing.T) *api {
	t.Helper()
	gin.SetMode(gin.TestMode)
	log := zap.NewNop().Sugar()
	users, err := auth.NewUserStore(nil, "samet@test.local", "admin-password", log)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := users.Load(settings{}, log); err != nil {
		t.Fatal(err)
	}
	a := &api{t: t, dir: t.TempDir(), users: users, rooms: &rooms{in: map[string]map[string]bool{}}, clock: time.Now()}
	a.tokens = auth.NewManager(config.AuthConfig{JWTSecret: strings.Repeat("s", 40), TokenExpiry: time.Hour, RefreshExpiry: time.Hour}, log)
	a.samet = users.List()[0]
	a.ayse = a.add("ayse@test.local", "Ayşe", false)
	a.guest = a.add("misafir@test.local", "Misafir", true)
	a.start()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { a.router.ServeHTTP(w, r) }))
	t.Cleanup(server.Close)
	a.url = server.URL
	return a
}

// start opens the chat on the files in a.dir, as a control plane that starts does.
func (a *api) start() {
	a.t.Helper()
	if a.db != nil {
		a.db.Close()
	}
	var err error
	if a.db, err = store.OpenChats(filepath.Join(a.dir, "chat.db")); err != nil {
		a.t.Fatal(err)
	}
	db := a.db
	a.t.Cleanup(func() { db.Close() })
	options := chat.Options{
		Authenticate: func(token string) (string, bool) {
			claims, err := a.tokens.ValidateToken(token)
			if err != nil {
				return "", false
			}
			return claims.Subject, true
		},
		FilesDir: filepath.Join(a.dir, "files"), MaxFile: 1000, MaxTotal: 1500, Hold: a.hold, Meetings: a.rooms, Log: zap.NewNop().Sugar(),
	}
	if a.phones != nil {
		options.Push = a.phones
	}
	if a.chats, err = chat.New(a.db, a.users, options); err != nil {
		a.t.Fatal(err)
	}
	a.chats.SetNow(func() time.Time { a.mu.Lock(); defer a.mu.Unlock(); return a.clock })
	a.router = gin.New()
	g := a.router.Group("/api/v1", a.tokens.GinMiddleware(), auth.RequireKind(auth.KindUser, auth.KindMeeting))
	a.chats.RegisterRoutes(g, a.router.Group("/api/v1"))
}

// hold is a limit of 1200 bytes for Ayşe.
func (a *api) hold(user string, size int64) (func(), error) {
	used, err := a.chats.Stored([]string{user})
	if err != nil {
		return nil, err
	}
	if a.ayse.ID == user && used+size > 1200 {
		return nil, quota.ErrFull
	}
	a.held++
	return func() { a.held-- }, nil
}

func (a *api) pass(d time.Duration) {
	a.mu.Lock()
	a.clock = a.clock.Add(d)
	a.mu.Unlock()
	a.chats.CheckCalls()
}

func (a *api) add(email, name string, guest bool) *auth.User {
	a.t.Helper()
	role := auth.RoleMember
	if guest {
		role = auth.RoleMeeting
	}
	u, err := a.users.Add(auth.NewAccount{Email: email, Name: name, Password: "some-password", Access: auth.Access{Role: role}})
	if err != nil {
		a.t.Fatal(err)
	}
	return u
}

// stranger adds a full account of another company.
func (a *api) stranger(email string) *auth.User {
	a.t.Helper()
	u, err := a.users.Add(auth.NewAccount{Email: email, Password: "some-password", Company: "c_other"})
	if err != nil {
		a.t.Fatal(err)
	}
	return u
}

func (a *api) token(u *auth.User) string {
	a.t.Helper()
	pair, err := a.tokens.GenerateUserToken(u)
	if err != nil {
		a.t.Fatal(err)
	}
	return pair.AccessToken
}

func (a *api) request(u *auth.User, method, path, body string, header ...string) *httptest.ResponseRecorder {
	a.t.Helper()
	req := httptest.NewRequest(method, "/api/v1/chat"+path, strings.NewReader(body))
	if u != nil {
		req.Header.Set("Authorization", "Bearer "+a.token(u))
	}
	for i := 0; i+1 < len(header); i += 2 {
		req.Header.Set(header[i], header[i+1])
	}
	w := httptest.NewRecorder()
	a.router.ServeHTTP(w, req)
	return w
}

// want runs a request and fails the test unless it answers with this status and code.
func (a *api) want(status int, code string, u *auth.User, method, path, body string, header ...string) obj {
	a.t.Helper()
	w := a.request(u, method, path, body, header...)
	out := obj{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	if c, _ := out["code"].(string); w.Code != status || c != code {
		a.t.Fatalf("%s %s by %s: %d %s, want %d %q", method, path, u.Email, w.Code, w.Body, status, code)
	}
	return out
}

func (a *api) between(u, other *auth.User) string {
	a.t.Helper()
	return a.want(200, "", u, "POST", "/chats", `{"person":"`+other.ID+`"}`)["chat"].(obj)["id"].(string)
}

func (a *api) group(u *auth.User, title string, others ...*auth.User) string {
	a.t.Helper()
	var ids []string
	for _, o := range others {
		ids = append(ids, o.ID)
	}
	body, _ := json.Marshal(obj{"title": title, "people": ids})
	return a.want(200, "", u, "POST", "/chats", string(body))["chat"].(obj)["id"].(string)
}

func (a *api) say(u *auth.User, id, text string) int64 {
	a.t.Helper()
	body, _ := json.Marshal(obj{"text": text})
	return int64(a.want(201, "", u, "POST", "/chats/"+id+"/messages", string(body))["message"].(obj)["id"].(float64))
}

// chat is a conversation as u's panel lists it; nil when it does not.
func (a *api) chat(u *auth.User, id string) obj {
	a.t.Helper()
	for _, c := range a.want(200, "", u, "GET", "", "")["chats"].([]any) {
		if c.(obj)["id"] == id {
			return c.(obj)
		}
	}
	return nil
}

// lines is what u reads in a conversation, events as "<what>".
func (a *api) lines(u *auth.User, id string) []string {
	a.t.Helper()
	out := []string{}
	for _, m := range a.want(200, "", u, "GET", "/chats/"+id+"/messages", "")["messages"].([]any) {
		m := m.(obj)
		if e, ok := m["event"].(obj); ok {
			out = append(out, "<"+e["what"].(string)+">")
		} else {
			out = append(out, m["text"].(string))
		}
	}
	return out
}

func (a *api) reads(u *auth.User, id string, want ...string) {
	a.t.Helper()
	if got := a.lines(u, id); !slices.Equal(got, want) {
		a.t.Fatalf("%s reads %q, want %q", u.Email, got, want)
	}
}

func TestConversationOfTwo(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	if a.chat(a.ayse, id) != nil {
		t.Fatal("an empty conversation is listed for the other one")
	}
	if a.chat(a.samet, id) == nil || a.between(a.ayse, a.samet) != id {
		t.Fatal("two people have one conversation, whoever opens it")
	}

	first := a.say(a.samet, id, "  Merhaba\n")
	second := a.say(a.samet, id, "Nasılsın?")
	a.reads(a.ayse, id, "Merhaba", "Nasılsın?")
	if c := a.chat(a.ayse, id); c["unread"] != 2.0 || c["last"].(obj)["text"] != "Nasılsın?" || c["last"].(obj)["name"] != "samet" {
		t.Fatalf("listed as %v", c)
	}
	if c := a.chat(a.samet, id); c["unread"] != 0.0 {
		t.Fatalf("one's own messages are unread: %v", c)
	}
	a.want(204, "", a.ayse, "PUT", "/chats/"+id+"/read", fmt.Sprintf(`{"message":%d}`, first))
	a.want(400, "bad_request", a.ayse, "PUT", "/chats/"+id+"/read", fmt.Sprintf(`{"message":%d}`, second+1))
	if c := a.chat(a.ayse, id); c["unread"] != 1.0 {
		t.Fatalf("after reading one: %v", c["unread"])
	}

	edit := fmt.Sprintf("/messages/%d", second)
	a.want(403, "not_yours", a.ayse, "PUT", edit, `{"text":"x"}`)
	a.want(403, "not_yours", a.ayse, "DELETE", edit, "")
	if m := a.want(200, "", a.samet, "PUT", edit, `{"text":"Naber?"}`)["message"].(obj); m["edited_at"] == nil {
		t.Fatalf("edited message %v", m)
	}
	a.reads(a.ayse, id, "Merhaba", "Naber?")
	a.want(204, "", a.samet, "DELETE", edit, "")
	a.reads(a.ayse, id, "Merhaba", "")
	if c := a.chat(a.ayse, id); c["unread"] != 0.0 {
		t.Fatalf("a deleted message is unread: %v", c)
	}
	a.want(403, "not_yours", a.samet, "PUT", edit, `{"text":"geri"}`)

	// To anybody else, an admin too, it does not exist.
	other := a.add("ali@test.local", "Ali", false)
	for _, r := range [][3]string{
		{"GET", "/chats/" + id + "/messages", ""},
		{"POST", "/chats/" + id + "/messages", `{"text":"x"}`},
		{"PUT", "/chats/" + id + "/read", fmt.Sprintf(`{"message":%d}`, first)},
		{"POST", "/chats/" + id + "/call", `{}`},
		{"POST", "/chats/" + id + "/call/answer", ``},
		{"PUT", fmt.Sprintf("/messages/%d", first), `{"text":"x"}`},
		{"POST", "/chats/" + id + "/files?name=a", "x"},
	} {
		a.want(404, "chat_not_found", other, r[0], r[1], r[2])
	}
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+id+"/messages", `{"text":"  "}`)
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+id+"/people", `{"people":["`+other.ID+`"]}`)
	a.want(400, "bad_request", a.samet, "POST", "/chats", `{"person":"`+a.samet.ID+`"}`)
}

func TestPagesOfMessages(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	for i := range 60 {
		a.say(a.samet, id, fmt.Sprint(i))
	}
	page := a.want(200, "", a.ayse, "GET", "/chats/"+id+"/messages", "")
	messages := page["messages"].([]any)
	if len(messages) != 50 || page["more"] != true || messages[0].(obj)["text"] != "10" {
		t.Fatalf("first page: %d messages, more %v, from %v", len(messages), page["more"], messages[0])
	}
	page = a.want(200, "", a.ayse, "GET", fmt.Sprintf("/chats/%s/messages?before=%v", id, messages[0].(obj)["id"]), "")
	messages = page["messages"].([]any)
	if len(messages) != 10 || page["more"] != false || messages[9].(obj)["text"] != "9" {
		t.Fatalf("second page: %v", page)
	}
}

func TestGuestsOnlyAnswer(t *testing.T) {
	a := newAPI(t)
	a.want(403, "guest", a.guest, "POST", "/chats", `{"person":"`+a.samet.ID+`"}`)
	a.want(403, "guest", a.guest, "POST", "/chats", `{"title":"Grup","people":["`+a.samet.ID+`"]}`)
	if o := a.want(200, "", a.guest, "GET", "", ""); len(o["people"].([]any)) != 0 || o["can_start"] != false {
		t.Fatalf("a guest sees %v", o)
	}
	if o := a.want(200, "", a.ayse, "GET", "", ""); len(o["people"].([]any)) != 2 || o["can_start"] != true {
		t.Fatalf("a member sees %v", o)
	}
	id := a.between(a.samet, a.guest)
	a.say(a.samet, id, "Hoş geldiniz")
	a.say(a.guest, id, "Hoş bulduk")
	a.reads(a.samet, id, "Hoş geldiniz", "Hoş bulduk")

	group := a.group(a.samet, "Proje", a.guest)
	a.want(403, "guest", a.guest, "PUT", "/chats/"+group, `{"title":"x"}`)
	a.want(403, "guest", a.guest, "POST", "/chats/"+group+"/people", `{"people":["`+a.ayse.ID+`"]}`)
	a.want(403, "not_yours", a.guest, "DELETE", "/chats/"+group+"/people/"+a.samet.ID, "")
	a.want(204, "", a.guest, "DELETE", "/chats/"+group+"/people/"+a.guest.ID, "")
}

func TestGroups(t *testing.T) {
	a := newAPI(t)
	ali := a.add("ali@test.local", "Ali", false)
	id := a.group(a.ayse, " Proje\nekibi ", a.samet)
	a.say(a.ayse, id, "eski")
	a.want(204, "", a.samet, "POST", "/chats/"+id+"/people", `{"people":["`+ali.ID+`","`+a.ayse.ID+`"]}`)
	a.say(a.ayse, id, "yeni")
	a.reads(ali, id, "<added>", "yeni") // nothing from before
	a.reads(a.samet, id, "<created>", "eski", "<added>", "yeni")
	if c := a.chat(ali, id); c["title"] != "Proje ekibi" || len(c["members"].([]any)) != 3 || c["unread"] != 1.0 {
		t.Fatalf("listed as %v", c)
	}
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+id+"/people", `{"people":["`+ali.ID+`"]}`)
	a.want(204, "", ali, "PUT", "/chats/"+id, `{"title":"Ekip"}`)

	a.want(403, "not_yours", ali, "DELETE", "/chats/"+id+"/people/"+a.samet.ID, "")
	a.want(204, "", a.ayse, "DELETE", "/chats/"+id+"/people/"+ali.ID, "")
	a.want(404, "chat_not_found", ali, "GET", "/chats/"+id+"/messages", "")
	if a.chat(ali, id) != nil {
		t.Fatal("still listed for somebody who was removed")
	}
	a.say(a.ayse, id, "Ali yokken")
	a.want(204, "", a.ayse, "POST", "/chats/"+id+"/people", `{"people":["`+ali.ID+`"]}`)
	a.reads(ali, id, "<added>")
}

func TestDeletedAccount(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	a.say(a.ayse, id, "Hoşça kal")
	group := a.group(a.samet, "Grup", a.ayse, a.guest)
	if err := a.users.Remove(a.ayse.ID); err != nil {
		t.Fatal(err)
	}
	a.chats.AccountRemoved(a.ayse.ID)
	c := a.chat(a.samet, id)
	i := slices.IndexFunc(c["members"].([]any), func(m any) bool { return m.(obj)["id"] == a.ayse.ID })
	if m := c["members"].([]any)[i].(obj); m["gone"] != true || m["name"] != "Ayşe" || c["last"].(obj)["name"] != "Ayşe" {
		t.Fatalf("listed as %v", c)
	}
	a.want(409, "alone", a.samet, "POST", "/chats/"+id+"/messages", `{"text":"x"}`)
	a.want(409, "alone", a.samet, "POST", "/chats/"+id+"/call", `{}`)
	if n := len(a.chat(a.samet, group)["members"].([]any)); n != 2 {
		t.Fatalf("%d people in the group", n)
	}
}

func (a *api) upload(u *auth.User, id, name, typ, body string) string {
	a.t.Helper()
	return a.want(201, "", u, "POST", "/chats/"+id+"/files?name="+name, body, "Content-Type", typ)["file"].(obj)["id"].(string)
}

func (a *api) open(u *auth.User, file, query string) *httptest.ResponseRecorder {
	a.t.Helper()
	link := a.want(200, "", u, "POST", "/files/"+file+"/link", "")["link"].(string)
	return a.request(nil, "GET", "/open/"+link+"/x"+query, "")
}

func (a *api) onDisk() int {
	a.t.Helper()
	files, err := os.ReadDir(filepath.Join(a.dir, "files"))
	if err != nil {
		a.t.Fatal(err)
	}
	return len(files)
}

func TestFiles(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	picture := a.upload(a.samet, id, "tatil%20%C3%A7i%C3%A7ek.png", "image/png", "PNG")
	page := a.upload(a.samet, id, "..%2F..%2Fsayfa.html", "text/html", "<script>")
	a.want(404, "chat_not_found", a.ayse, "POST", "/files/"+picture+"/link", "") // not sent yet
	a.want(400, "bad_request", a.ayse, "POST", "/chats/"+id+"/messages", `{"files":["`+picture+`"]}`)

	m := a.want(201, "", a.samet, "POST", "/chats/"+id+"/messages", `{"files":["`+picture+`","`+page+`"]}`)["message"].(obj)
	if f := m["files"].([]any)[1].(obj); f["name"] != "_.._sayfa.html" || f["type"] != "" || f["size"] != 8.0 {
		t.Fatalf("sent as %v", f)
	}
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+id+"/messages", `{"files":["`+picture+`"]}`) // once
	a.want(404, "chat_not_found", a.guest, "POST", "/files/"+picture+"/link", "")

	w := a.open(a.ayse, picture, "")
	h := w.Header()
	if w.Code != 200 || w.Body.String() != "PNG" || h.Get("Content-Type") != "image/png" || h.Get("X-Content-Type-Options") != "nosniff" ||
		h.Get("Content-Disposition") != "inline; filename*=utf-8''tatil%20%C3%A7i%C3%A7ek.png" || !strings.Contains(h.Get("Content-Security-Policy"), "sandbox") {
		t.Fatalf("picture: %d %q %v", w.Code, w.Body, h)
	}
	if d := a.open(a.ayse, picture, "?download=1").Header().Get("Content-Disposition"); !strings.HasPrefix(d, "attachment") {
		t.Fatalf("download: %s", d)
	}
	// Whatever could run in the panel's address is only offered to save.
	h = a.open(a.ayse, page, "").Header()
	if h.Get("Content-Type") != "application/octet-stream" || !strings.HasPrefix(h.Get("Content-Disposition"), "attachment") {
		t.Fatalf("page: %v", h)
	}

	link := a.want(200, "", a.ayse, "POST", "/files/"+picture+"/link", "")["link"].(string)
	if w := a.request(nil, "GET", "/open/"+link[:len(link)-1]+"/x", ""); w.Code != 404 {
		t.Fatalf("a changed link opens: %d", w.Code)
	}
	a.pass(7 * time.Hour)
	if w := a.request(nil, "GET", "/open/"+link+"/x", ""); w.Code != 404 {
		t.Fatalf("an old link opens: %d", w.Code)
	}

	a.want(204, "", a.samet, "DELETE", fmt.Sprintf("/messages/%v", m["id"]), "")
	a.want(404, "chat_not_found", a.ayse, "POST", "/files/"+picture+"/link", "")
	if n := a.onDisk(); n != 0 {
		t.Fatalf("%d files left of a deleted message", n)
	}
}

func TestWhatNobodyIsLeftOfIsDeleted(t *testing.T) {
	a := newAPI(t)
	can := a.add("can@test.local", "Can", false)
	pair, shared := a.between(a.ayse, can), a.between(a.samet, a.ayse)
	for _, id := range []string{pair, shared} {
		file := a.upload(a.ayse, id, "dosya", "", "12345")
		a.want(201, "", a.ayse, "POST", "/chats/"+id+"/messages", `{"text":"bak","files":["`+file+`"]}`)
	}
	remove := func(u *auth.User) {
		t.Helper()
		if err := a.users.Remove(u.ID); err != nil {
			t.Fatal(err)
		}
		a.chats.AccountRemoved(u.ID)
		a.chats.Forget(u.ID)
	}
	remove(a.ayse)
	if n := a.onDisk(); n != 2 {
		t.Fatalf("%d files, want both: somebody is still in each conversation", n)
	}
	// What the deleted account sent still takes room of those it was sent to.
	if size, err := a.chats.Stored([]string{can.ID}); err != nil || size != 5 {
		t.Errorf("Can's conversations take %d: %v", size, err)
	}
	remove(can)
	if _, err := a.db.Chat(pair); !errors.Is(err, chat.ErrNotFound) {
		t.Errorf("the conversation nobody is left of: %v", err)
	}
	if n := a.onDisk(); n != 1 {
		t.Errorf("%d files, want the one that Samet still reads", n)
	}
	a.reads(a.samet, shared, "bak")
}

func TestFilesOfAFullCompany(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	first := a.upload(a.ayse, id, "a", "", strings.Repeat("x", 900))
	a.want(507, "quota", a.ayse, "POST", "/chats/"+id+"/files?name=b", strings.Repeat("x", 301))
	// The limit is hers: Samet has none.
	a.upload(a.samet, id, "c", "", strings.Repeat("x", 301))
	a.want(204, "", a.ayse, "DELETE", "/files/"+first, "")
	a.upload(a.ayse, id, "b", "", strings.Repeat("x", 301))
	if a.held != 0 {
		t.Errorf("%d files are still on their way", a.held)
	}
}

func TestFileLimits(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	a.want(413, "too_large", a.samet, "POST", "/chats/"+id+"/files?name=a", strings.Repeat("x", 1001))
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+id+"/files?name=", "x")
	first := a.upload(a.samet, id, "a", "", strings.Repeat("x", 1000))
	a.want(507, "full", a.samet, "POST", "/chats/"+id+"/files?name=b", strings.Repeat("x", 501))
	a.want(404, "chat_not_found", a.ayse, "DELETE", "/files/"+first, "")
	a.want(204, "", a.samet, "DELETE", "/files/"+first, "")

	// A file that stops halfway leaves nothing.
	req, _ := http.NewRequest("POST", a.url+"/api/v1/chat/chats/"+id+"/files?name=c", strings.NewReader("half"))
	req.ContentLength = 100
	req.Header.Set("Authorization", "Bearer "+a.token(a.samet))
	if res, err := http.DefaultClient.Do(req); err == nil {
		res.Body.Close()
		if res.StatusCode < 400 {
			t.Fatalf("half a file: %d", res.StatusCode)
		}
	}
	deadline := time.Now().Add(5 * time.Second)
	for a.onDisk() != 0 && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	if n := a.onDisk(); n != 0 {
		t.Fatalf("%d files left", n)
	}

	a.upload(a.samet, id, "d", "", "never sent")
	a.pass(23 * time.Hour)
	a.chats.DropUnsent()
	if a.onDisk() != 1 {
		t.Fatal("deleted too early")
	}
	a.pass(2 * time.Hour)
	a.chats.DropUnsent()
	if a.onDisk() != 0 {
		t.Fatal("a file that was never sent stays")
	}
}

func (a *api) ring(u *auth.User, id string) string {
	a.t.Helper()
	return a.want(200, "", u, "POST", "/chats/"+id+"/call", `{"video":true}`)["meeting"].(string)
}

// rings is whether a call rings for u, and its state; "" without a call.
func (a *api) rings(u *auth.User, id string) (bool, string) {
	a.t.Helper()
	c, ok := a.chat(u, id)["call"].(obj)
	if !ok {
		return false, ""
	}
	return c["rings"].(bool), c["state"].(string)
}

func (a *api) wantRings(u *auth.User, id string, rings bool, state string) {
	a.t.Helper()
	if r, s := a.rings(u, id); r != rings || s != state {
		a.t.Fatalf("for %s: rings %v, %q, want %v, %q", u.Email, r, s, rings, state)
	}
}

// ended checks how the last call went, for whom it counts as unread, and that its meeting is closed.
func (a *api) ended(id, state string, unread bool) obj {
	a.t.Helper()
	c := a.chat(a.ayse, id)
	call := c["last"].(obj)["call"].(obj)
	if call["state"] != state || c["call"] != nil || (c["unread"] != 0.0) != unread {
		a.t.Fatalf("%v, want %s, unread %v", c, state, unread)
	}
	if n := a.rooms.open(); n != 0 {
		a.t.Fatalf("%d meetings left open", n)
	}
	a.want(204, "", a.ayse, "PUT", "/chats/"+id+"/read", fmt.Sprintf(`{"message":%v}`, c["last"].(obj)["id"]))
	return call
}

func TestCallOfTwo(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	room := a.ring(a.samet, id)
	a.wantRings(a.ayse, id, true, chat.Ringing)
	a.wantRings(a.samet, id, false, chat.Ringing)
	if c, isCall, ok := a.chats.CallOf(room, a.ayse.ID); c != id || !isCall || !ok {
		t.Fatal("the one who is called may not come in")
	}
	if _, isCall, ok := a.chats.CallOf(room, a.guest.ID); !isCall || ok {
		t.Fatal("somebody else may come in")
	}
	if _, isCall, _ := a.chats.CallOf("abc-defg-hij", a.samet.ID); isCall {
		t.Fatal("any meeting is a call")
	}

	// She calls him at the same time: it is the same call, and answered.
	if a.ring(a.ayse, id) != room {
		t.Fatal("two calls in one conversation")
	}
	a.wantRings(a.ayse, id, false, chat.Active)
	a.pass(50 * time.Second) // she takes her time to come in
	a.wantRings(a.ayse, id, false, chat.Active)
	a.rooms.set(room, a.samet, a.ayse)
	a.pass(10 * time.Minute)
	a.want(204, "", a.ayse, "POST", "/chats/"+id+"/call/end", "")
	call := a.ended(id, chat.Ended, false)
	from, _ := time.Parse(time.RFC3339, call["answered"].(string))
	to, _ := time.Parse(time.RFC3339, call["ended"].(string))
	if d := to.Sub(from).Round(time.Second); d != 10*time.Minute+50*time.Second {
		t.Fatalf("lasted %v", d)
	}
	a.want(204, "", a.samet, "POST", "/chats/"+id+"/call/end", "") // already over
	a.want(410, "call_over", a.samet, "POST", "/chats/"+id+"/call/answer", "")

	a.ring(a.samet, id)
	a.want(204, "", a.ayse, "POST", "/chats/"+id+"/call/decline", "")
	a.ended(id, chat.Declined, false)

	a.ring(a.samet, id)
	a.want(204, "", a.samet, "POST", "/chats/"+id+"/call/end", "")
	a.ended(id, chat.Canceled, true)

	a.ring(a.samet, id)
	a.pass(44 * time.Second)
	a.wantRings(a.ayse, id, true, chat.Ringing)
	a.pass(2 * time.Second)
	a.ended(id, chat.Missed, true)
}

func TestCallEndsWhenOneIsLeft(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	room := a.ring(a.samet, id)
	a.want(200, "", a.ayse, "POST", "/chats/"+id+"/call/answer", "")
	a.rooms.set(room, a.samet, a.ayse)
	a.pass(time.Minute)
	a.rooms.set(room, a.samet)
	a.pass(time.Second)
	a.pass(15 * time.Second)
	a.rooms.set(room, a.samet, a.ayse) // back from a tunnel
	a.pass(time.Second)
	a.rooms.set(room, a.samet)
	a.pass(time.Second)
	a.rooms.mu.Lock()
	a.rooms.down = true
	a.rooms.mu.Unlock()
	a.pass(time.Hour) // a media server that does not answer ends nothing
	a.wantRings(a.ayse, id, false, chat.Active)
	a.rooms.mu.Lock()
	a.rooms.down = false
	a.rooms.mu.Unlock()
	a.pass(time.Second)
	call := a.ended(id, chat.Ended, false)
	from, _ := time.Parse(time.RFC3339, call["answered"].(string))
	to, _ := time.Parse(time.RFC3339, call["ended"].(string))
	if d := to.Sub(from).Round(time.Second); d != 78*time.Second {
		t.Fatalf("lasted %v, with the time nobody was there", d)
	}
}

func TestCallInAGroup(t *testing.T) {
	a := newAPI(t)
	id := a.group(a.samet, "Grup", a.ayse, a.guest)
	room := a.ring(a.guest, id) // a guest may call where they are
	a.want(204, "", a.ayse, "POST", "/chats/"+id+"/call/decline", "")
	a.wantRings(a.samet, id, true, chat.Ringing)
	a.wantRings(a.ayse, id, false, chat.Ringing)
	a.want(200, "", a.samet, "POST", "/chats/"+id+"/call/answer", "")
	if a.ring(a.ayse, id) != room { // she changed her mind
		t.Fatal("a second call")
	}
	a.rooms.set(room, a.guest)
	a.pass(time.Hour) // one is enough: others may come
	a.wantRings(a.ayse, id, false, chat.Active)
	a.want(403, "not_yours", a.ayse, "POST", "/chats/"+id+"/call/end", "")
	a.rooms.set(room)
	a.pass(time.Second)
	a.pass(21 * time.Second)
	a.ended(id, chat.Ended, false)

	a.ring(a.samet, id)
	a.want(204, "", a.guest, "POST", "/chats/"+id+"/call/decline", "")
	a.want(204, "", a.ayse, "DELETE", "/chats/"+id+"/people/"+a.ayse.ID, "") // the last it rang for leaves
	if _, state := a.rings(a.samet, id); state != "" || a.rooms.open() != 0 {
		t.Fatalf("still %q", state)
	}
}

func TestCallsOutliveARestart(t *testing.T) {
	a := newAPI(t)
	id := a.between(a.samet, a.ayse)
	room := a.ring(a.samet, id)
	a.start()
	a.wantRings(a.ayse, id, true, chat.Ringing)
	a.want(200, "", a.ayse, "POST", "/chats/"+id+"/call/answer", "")
	a.start()
	a.wantRings(a.ayse, id, false, chat.Active)
	if _, isCall, ok := a.chats.CallOf(room, a.ayse.ID); !isCall || !ok {
		t.Fatal("the call is forgotten")
	}
	a.want(204, "", a.samet, "POST", "/chats/"+id+"/call/end", "")
	a.ended(id, chat.Ended, false)
}

// panel is an open page.
type panel struct {
	t  *testing.T
	ws *websocket.Conn
}

func (a *api) panel(token string) *panel {
	a.t.Helper()
	ws, _, err := websocket.DefaultDialer.Dial("ws"+strings.TrimPrefix(a.url, "http")+"/api/v1/chat/live", nil)
	if err != nil {
		a.t.Fatal(err)
	}
	a.t.Cleanup(func() { ws.Close() })
	if err := ws.WriteJSON(obj{"token": token}); err != nil {
		a.t.Fatal(err)
	}
	return &panel{a.t, ws}
}

func (p *panel) next() (obj, error) {
	_ = p.ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	var m obj
	err := p.ws.ReadJSON(&m)
	return m, err
}

func (p *panel) want(typ string) obj {
	p.t.Helper()
	m, err := p.next()
	if err != nil || m["type"] != typ {
		p.t.Fatalf("got %v, %v, want %q", m, err, typ)
	}
	return m
}

func TestLiveUpdates(t *testing.T) {
	a := newAPI(t)
	bad := a.panel("nonsense")
	if _, err := bad.next(); !websocket.IsCloseError(err, 4401) {
		t.Fatalf("without a token: %v", err)
	}
	samet := a.panel(a.token(a.samet))
	samet.want("ready")
	ayse := a.panel(a.token(a.ayse))
	ayse.want("ready")
	if p := samet.want("presence"); p["user_id"] != a.ayse.ID || p["online"] != true {
		t.Fatalf("presence %v", p)
	}
	guest := a.panel(a.token(a.guest)) // who shares no conversation with anybody
	guest.want("ready")
	samet.want("presence")
	ayse.want("presence")

	id := a.between(a.samet, a.ayse)
	a.say(a.samet, id, "Merhaba")
	if u := ayse.want("chat"); u["message"].(obj)["text"] != "Merhaba" || u["chat"].(obj)["unread"] != 1.0 {
		t.Fatalf("update %v", u)
	}
	if u := samet.want("chat"); u["chat"].(obj)["unread"] != 0.0 {
		t.Fatalf("update %v", u)
	}

	group := a.group(a.samet, "Grup", a.ayse)
	samet.want("chat")
	ayse.want("chat")
	a.want(204, "", a.samet, "DELETE", "/chats/"+group+"/people/"+a.ayse.ID, "")
	if g := ayse.want("gone"); g["chat_id"] != group {
		t.Fatalf("gone %v", g)
	}
	samet.want("chat")

	// A page that is loaded again was never away; closing it for good is.
	ayse.ws.Close()
	ayse = a.panel(a.token(a.ayse))
	ayse.want("ready")
	ayse.ws.Close()
	if p := samet.want("presence"); p["user_id"] != a.ayse.ID || p["online"] != false {
		t.Fatalf("presence %v", p)
	}

	if err := a.users.Remove(a.guest.ID); err != nil {
		t.Fatal(err)
	}
	a.chats.AccountRemoved(a.guest.ID)
	// All the guest ever got: nothing about conversations they are not in.
	if m, err := guest.next(); err == nil {
		t.Fatalf("a deleted account still gets %v", m)
	}
}

func TestOpenPanelsGetTheNewListOfPeople(t *testing.T) {
	a := newAPI(t)
	samet, other := a.panel(a.token(a.samet)), a.panel(a.token(a.stranger("other@beta.test")))
	samet.want("ready")
	other.want("ready")
	listed := func(email string) bool {
		for _, p := range samet.want("people")["people"].([]any) {
			if p.(obj)["email"] == email {
				return true
			}
		}
		return false
	}

	added, err := a.users.Add(auth.NewAccount{Email: "yeni@b.c", Password: "some-password", Company: a.samet.Company})
	if err != nil {
		t.Fatal(err)
	}
	a.chats.PeopleChanged(added.Company)
	if !listed("yeni@b.c") {
		t.Fatal("the new account is not in the list")
	}
	if err := a.users.Remove(added.ID); err != nil {
		t.Fatal(err)
	}
	a.chats.PeopleChanged(added.Company)
	if listed("yeni@b.c") {
		t.Fatal("the deleted account is still in the list")
	}

	// The other company hears of its own accounts only.
	a.stranger("mate@beta.test")
	a.chats.PeopleChanged("c_other")
	if got := other.want("people")["people"].([]any); len(got) != 1 || got[0].(obj)["email"] != "mate@beta.test" {
		t.Fatalf("the other company got %v", got)
	}
}

func TestCompaniesDoNotSeeEachOther(t *testing.T) {
	a := newAPI(t)
	other := a.stranger("other@beta.test")
	mate := a.stranger("mate@beta.test")
	names := func(u *auth.User) []string {
		var out []string
		for _, p := range a.want(200, "", u, "GET", "", "")["people"].([]any) {
			out = append(out, p.(obj)["email"].(string))
		}
		return out
	}
	if got := names(a.samet); slices.Contains(got, other.Email) || !slices.Contains(got, a.ayse.Email) {
		t.Fatalf("samet can write to %v", got)
	}
	if got := names(other); !slices.Equal(got, []string{mate.Email}) {
		t.Fatalf("the other company can write to %v", got)
	}
	a.want(400, "bad_request", a.samet, "POST", "/chats", `{"person":"`+other.ID+`"}`)
	a.want(400, "bad_request", other, "POST", "/chats", `{"title":"Grup","people":["`+mate.ID+`","`+a.ayse.ID+`"]}`)
	group := a.group(a.ayse, "Grup", a.samet)
	a.want(400, "bad_request", a.samet, "POST", "/chats/"+group+"/people", `{"people":["`+other.ID+`"]}`)

	watch := a.panel(a.token(a.samet))
	watch.want("ready")
	hidden := a.panel(a.token(other))
	hidden.want("ready")
	seen := a.panel(a.token(a.ayse))
	seen.want("ready")
	if p := watch.want("presence"); p["user_id"] != a.ayse.ID {
		t.Fatalf("told of %v", p)
	}
}

// That an account was there, and is gone, is its company's business.
func TestADeletedAccountLeavesQuietly(t *testing.T) {
	a := newAPI(t)
	mate := a.stranger("mate@beta.test")
	gone := a.panel(a.token(mate))
	gone.want("ready")
	watch := a.panel(a.token(a.samet))
	watch.want("ready")
	if err := a.users.Remove(mate.ID); err != nil {
		t.Fatal(err)
	}
	a.chats.AccountRemoved(mate.ID)
	seen := a.panel(a.token(a.ayse))
	seen.want("ready")
	a.pass(0)
	if p := watch.want("presence"); p["user_id"] != a.ayse.ID {
		t.Fatalf("samet is told of %v", p)
	}
	_ = watch.ws.SetReadDeadline(time.Now().Add(300 * time.Millisecond))
	var m obj
	if err := watch.ws.ReadJSON(&m); err == nil {
		t.Fatalf("samet is told %v", m)
	}
}
