package meetings_test

import (
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"maps"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/golang-jwt/jwt/v5"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/meetings"
	"uzek.local/control-plane/internal/store"
)

const (
	key    = "uzek"
	secret = "0123456789abcdef0123456789abcdef"
	device = "pc00000001"
)

type claims struct {
	jwt.RegisteredClaims
	Name     string         `json:"name"`
	Metadata string         `json:"metadata"`
	Video    map[string]any `json:"video"`
}

func parse(t *testing.T, token string) claims {
	t.Helper()
	var c claims
	if _, err := jwt.ParseWithClaims(token, &c, func(*jwt.Token) (any, error) { return []byte(secret), nil }, jwt.WithIssuer(key)); err != nil {
		t.Fatalf("token: %v", err)
	}
	return c
}

type call struct {
	method string
	body   map[string]any
}

// media is LiveKit as far as the control plane sees it.
type media struct {
	t     *testing.T
	mu    sync.Mutex
	rooms map[string][]string // room -> identities
	calls []call
	seen  []string // paths of proxied requests, with their query
	down  bool
}

func (m *media) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.down {
		w.WriteHeader(http.StatusBadGateway)
		return
	}
	method, isCall := strings.CutPrefix(r.URL.Path, "/twirp/livekit.RoomService/")
	if !isCall {
		m.seen = append(m.seen, r.URL.String())
		w.Header().Set("Access-Control-Allow-Origin", "*")
		fmt.Fprint(w, "success")
		return
	}
	grant := parse(m.t, strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")).Video
	var body map[string]any
	if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
		m.t.Errorf("%s: %v", method, err)
	}
	room, _ := body["room"].(string)
	switch method {
	case "ListRooms":
		if grant["roomList"] != true {
			m.t.Errorf("%s with %v", method, grant)
		}
		rooms := []map[string]any{}
		for name, who := range m.rooms {
			rooms = append(rooms, map[string]any{"name": name, "num_participants": len(who)})
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"rooms": rooms})
		return
	case "DeleteRoom":
		if grant["roomCreate"] != true {
			m.t.Errorf("%s with %v", method, grant)
		}
	default:
		if grant["roomAdmin"] != true || grant["room"] != room {
			m.t.Errorf("%s on %s with %v", method, room, grant)
		}
	}
	m.calls = append(m.calls, call{method, body})
	who, open := m.rooms[room]
	if !open {
		w.WriteHeader(http.StatusNotFound)
		fmt.Fprint(w, `{"code":"not_found","msg":"requested room does not exist"}`)
		return
	}
	switch method {
	case "ListParticipants":
		list := []map[string]any{}
		for _, id := range who {
			list = append(list, map[string]any{"identity": id})
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"participants": list})
		return
	case "RemoveParticipant":
		m.rooms[room] = slices.DeleteFunc(who, func(id string) bool { return id == body["identity"] })
	case "DeleteRoom":
		delete(m.rooms, room)
	}
	fmt.Fprint(w, "{}")
}

func (m *media) called(method string) []map[string]any {
	m.mu.Lock()
	defer m.mu.Unlock()
	var out []map[string]any
	for _, c := range m.calls {
		if c.method == method {
			out = append(out, c.body)
		}
	}
	return out
}

func (m *media) enter(room string, who ...string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.rooms[room] = append(m.rooms[room], who...)
}

type settings map[string]string

func (s settings) GetSetting(k string) (string, bool, error) { v, ok := s[k]; return v, ok, nil }
func (s settings) SetSetting(k, v string) error              { s[k] = v; return nil }
func (s settings) SetSettings(all map[string]string) error   { maps.Copy(s, all); return nil }

// api is a control plane with an admin and, once added, other accounts.
type api struct {
	t      *testing.T
	media  *media
	users  *auth.UserStore
	tokens *auth.Manager
	rooms  *meetings.Service
	router *gin.Engine
	url    string

	db       *store.Meetings
	plans    *store.Calendar
	guests   *store.Guests
	server   string // the media server's address
	recorded string // the folder of recordings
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
	db, err := store.OpenMeetings(filepath.Join(t.TempDir(), "meetings.db"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	plans, err := store.OpenCalendar(filepath.Join(t.TempDir(), "calendar.db"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { plans.Close() })
	guests, err := store.OpenGuests(filepath.Join(t.TempDir(), "guests.db"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { guests.Close() })
	a := &api{
		t: t, users: users, media: &media{t: t, rooms: map[string][]string{}},
		db: db, plans: plans, guests: guests, recorded: filepath.Join(t.TempDir(), "meeting-recordings"),
	}
	server := httptest.NewServer(a.media)
	t.Cleanup(server.Close)
	a.server = server.URL
	a.tokens = auth.NewManager(config.AuthConfig{JWTSecret: strings.Repeat("s", 40), TokenExpiry: time.Hour, RefreshExpiry: time.Hour}, log)
	a.tokens.SetUsers(users)
	return a.restart()
}

// restart returns the control plane as it is after a restart.
func (a *api) restart() *api {
	a.t.Helper()
	next := *a
	a = &next
	var err error
	a.rooms, err = meetings.New(a.db, a.users, meetings.Options{
		LiveKitURL: a.server, Key: key, Secret: secret, SecureURL: "https://panel.test", RecordingsDir: a.recorded, Calendar: a.plans, Guests: a.guests, Log: zap.NewNop().Sugar(),
		Operated: func(company string) bool { return company != "c_other" },
	})
	if err != nil {
		a.t.Fatal(err)
	}
	a.router = gin.New()
	g := a.router.Group("/api/v1", a.tokens.GinMiddleware(), auth.RequireKind(auth.KindUser, auth.KindMeeting))
	a.rooms.RegisterRoutes(g, a.router.Group("/api/v1"))
	a.router.GET(meetings.ProxyPath+"/*path", a.rooms.ProxyHandler())
	panel := httptest.NewServer(a.router)
	a.t.Cleanup(panel.Close)
	a.url = panel.URL
	return a
}

func (a *api) admin() *auth.User { return a.users.List()[0] }

func (a *api) add(email string, guest bool) *auth.User {
	a.t.Helper()
	role := auth.RoleMember
	if guest {
		role = auth.RoleMeeting
	}
	u, err := a.users.Add(auth.NewAccount{Email: email, Password: "some-password", Access: auth.Access{Role: role}})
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

func (a *api) call(u *auth.User, method, path, body string) (int, map[string]any) {
	a.t.Helper()
	pair, err := a.tokens.GenerateUserToken(u)
	if err != nil {
		a.t.Fatal(err)
	}
	req := httptest.NewRequest(method, "/api/v1/meetings"+path, strings.NewReader(body))
	req.Header.Set("Authorization", "Bearer "+pair.AccessToken)
	w := httptest.NewRecorder()
	a.router.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	return w.Code, out
}

// want runs a request and fails the test unless it answers with this status and code.
func (a *api) want(status int, code string, u *auth.User, method, path, body string) map[string]any {
	a.t.Helper()
	got, out := a.call(u, method, path, body)
	if c, _ := out["code"].(string); got != status || c != code {
		a.t.Fatalf("%s %s by %s: %d %v, want %d %q", method, path, u.Email, got, out, status, code)
	}
	return out
}

func (a *api) create(u *auth.User, body string) string {
	a.t.Helper()
	return a.want(http.StatusCreated, "", u, "POST", "", body)["meeting"].(map[string]any)["id"].(string)
}

func (a *api) join(u *auth.User, id string) claims {
	a.t.Helper()
	out := a.want(http.StatusOK, "", u, "POST", "/"+id+"/join", `{"name":"","device":"`+device+`"}`)
	c := parse(a.t, out["token"].(string))
	if c.Subject != out["identity"] {
		a.t.Fatalf("token for %q, told %q", c.Subject, out["identity"])
	}
	a.media.enter(id, c.Subject)
	return c
}

func (a *api) titles(u *auth.User) []string {
	a.t.Helper()
	var out []string
	for _, m := range a.want(http.StatusOK, "", u, "GET", "", "")["meetings"].([]any) {
		out = append(out, m.(map[string]any)["title"].(string))
	}
	return out
}

func TestInvitedPeopleSeeAMeetingAndJoinIt(t *testing.T) {
	a := newAPI(t)
	ayse, ali := a.add("ayse@test.local", false), a.add("ali@test.local", true)
	id := a.create(a.admin(), `{"title":"  Haftalık\n plan ","starts_at":"2027-01-04T07:00:00Z","invited":["`+ayse.ID+`"]}`)

	if got := a.titles(ayse); !slices.Equal(got, []string{"Haftalık plan"}) {
		t.Fatalf("invited sees %q", got)
	}
	if got := a.titles(ali); got != nil {
		t.Fatalf("not invited sees %q", got)
	}

	c := a.join(ali, id) // with the link
	if c.Name != "ali" || c.Video["room"] != id || c.Video["roomJoin"] != true || len(c.Video) != 2 {
		t.Fatalf("token: %+v", c)
	}
	if strings.Contains(c.Metadata, "@") || !strings.Contains(c.Metadata, `"host":false`) || !strings.Contains(c.Metadata, `"guest":true`) {
		t.Fatalf("metadata: %s", c.Metadata)
	}
	if left := time.Until(c.ExpiresAt.Time); left > 15*time.Minute {
		t.Fatalf("token lives %v", left)
	}
	if got := a.titles(ali); len(got) != 1 {
		t.Fatalf("after joining sees %q", got)
	}
	if !strings.Contains(a.join(a.admin(), id).Metadata, `"host":true`) {
		t.Fatal("the creator is not the host")
	}
}

func TestGuestsOnlyJoin(t *testing.T) {
	a := newAPI(t)
	guest := a.add("misafir@test.local", true)
	a.want(http.StatusForbidden, "guest", guest, "POST", "", `{"title":"x"}`)
	a.want(http.StatusForbidden, "guest", guest, "GET", "/people", "")
	if a.want(http.StatusOK, "", guest, "GET", "", "")["can_create"] != false {
		t.Fatal("a guest is offered to create meetings")
	}
}

func TestWhatAnswersToBadRequests(t *testing.T) {
	a := newAPI(t)
	id := a.create(a.admin(), `{}`)
	for _, c := range []struct {
		status             int
		code               string
		method, path, body string
	}{
		{400, "bad_request", "POST", "", `{"title":"` + strings.Repeat("a", 121) + `"}`},
		{400, "bad_request", "POST", "", `{"title":"x","invited":["u_nobody"]}`},
		{400, "bad_request", "POST", "/" + id + "/join", `{"device":"../../x"}`},
		{404, "meeting_not_found", "GET", "/abc-defg-hij", ""},
		{404, "meeting_not_found", "GET", "/ABC", ""},
		{403, "not_joined", "GET", "/" + id + "/messages", ""},
		{403, "not_joined", "POST", "/" + id + "/messages", `{"text":"x"}`},
	} {
		a.want(c.status, c.code, a.admin(), c.method, c.path, c.body)
	}
}

func TestWhileTheMediaServerIsDown(t *testing.T) {
	a := newAPI(t)
	id := a.create(a.admin(), `{}`)
	a.media.down = true
	a.want(503, "media_down", a.admin(), "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
	if out := a.want(200, "", a.admin(), "GET", "", ""); out["media"] != false || len(out["meetings"].([]any)) != 1 {
		t.Fatalf("list: %v", out)
	}
}

func TestChatIsKeptAndShownToTheRoom(t *testing.T) {
	a := newAPI(t)
	ayse := a.add("ayse@test.local", false)
	id := a.create(a.admin(), `{}`)
	a.join(a.admin(), id)
	a.join(ayse, id)

	a.want(400, "bad_request", ayse, "POST", "/"+id+"/messages", `{"text":"  \n "}`)
	a.want(201, "", ayse, "POST", "/"+id+"/messages", `{"name":"Ayşe","text":" merhaba <b>\nikinci satır "}`)

	sent := a.media.called("SendData")
	if len(sent) != 1 || sent[0]["topic"] != "chat" || sent[0]["kind"] != "RELIABLE" {
		t.Fatalf("sent to the room: %v", sent)
	}
	data, err := base64.StdEncoding.DecodeString(sent[0]["data"].(string))
	if err != nil {
		t.Fatal(err)
	}
	var live meetings.Message
	if err := json.Unmarshal(data, &live); err != nil {
		t.Fatal(err)
	}
	if live.Name != "Ayşe" || live.UserID != ayse.ID || live.Text != "merhaba <b>\nikinci satır" || live.ID == 0 {
		t.Fatalf("shown to the room: %+v", live)
	}
	kept := a.want(200, "", a.admin(), "GET", "/"+id+"/messages", "")["messages"].([]any)
	if len(kept) != 1 || kept[0].(map[string]any)["text"] != live.Text {
		t.Fatalf("kept: %v", kept)
	}
}

type answer struct {
	Code   int
	Body   string
	Header http.Header
}

// signal is a browser's request to LiveKit, through the control plane.
func (a *api) signal(path, token string) answer {
	a.t.Helper()
	req, err := http.NewRequest("GET", a.url, nil)
	if err != nil {
		a.t.Fatal(err)
	}
	req.URL.Path = meetings.ProxyPath + path // as it is: http.Get would clean it
	req.URL.RawQuery = "access_token=" + token + "&sdk=js"
	res, err := http.DefaultTransport.RoundTrip(req)
	if err != nil {
		a.t.Fatal(err)
	}
	defer res.Body.Close()
	body, _ := io.ReadAll(res.Body)
	return answer{res.StatusCode, string(body), res.Header}
}

func TestTheHostRunsTheMeeting(t *testing.T) {
	a := newAPI(t)
	host, ayse, ali := a.add("host@test.local", false), a.add("ayse@test.local", false), a.add("ali@test.local", false)
	id := a.create(host, `{}`)
	a.join(host, id)
	out := a.want(200, "", ayse, "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
	token, who := out["token"].(string), out["identity"].(string)
	a.media.enter(id, who, ayse.ID+":phone0001")
	a.join(ali, id)

	a.want(403, "not_host", ali, "DELETE", "/"+id+"/participants/"+who, "")
	a.want(403, "not_host", ali, "POST", "/"+id+"/participants/"+who+"/mute", `{"track":"TR_abc"}`)
	a.want(403, "not_host", ali, "POST", "/"+id+"/end", "")
	a.want(403, "not_host", ali, "DELETE", "/"+id, "")
	a.want(403, "not_host", host, "DELETE", "/"+id+"/participants/"+host.ID+":"+device, "")

	a.want(204, "", host, "POST", "/"+id+"/participants/"+who+"/mute", `{"track":"TR_abc"}`)
	if m := a.media.called("MutePublishedTrack"); len(m) != 1 || m[0]["identity"] != who || m[0]["muted"] != true {
		t.Fatalf("muted: %v", m)
	}

	if w := a.signal("/rtc", token); w.Code != 200 {
		t.Fatalf("signaling before being removed: %d", w.Code)
	}
	a.want(204, "", host, "DELETE", "/"+id+"/participants/"+who, "")
	if left := a.media.called("RemoveParticipant"); len(left) != 2 {
		t.Fatalf("both devices should be out: %v", left)
	}
	// Neither a new token nor the old one lets them in again.
	a.want(403, "removed", ayse, "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
	if w := a.signal("/rtc", token); w.Code != 403 {
		t.Fatalf("signaling after being removed: %d", w.Code)
	}

	a.want(204, "", host, "POST", "/"+id+"/end", "")
	a.want(410, "ended", ali, "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
	a.want(200, "", ali, "GET", "/"+id+"/messages", "")
	a.join(host, id) // goes on
	a.join(ali, id)

	a.want(204, "", host, "DELETE", "/"+id, "")
	a.want(404, "meeting_not_found", ali, "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
}

func TestRaisedHand(t *testing.T) {
	a := newAPI(t)
	id := a.create(a.admin(), `{}`)
	who := a.join(a.admin(), id).Subject
	for _, raised := range []bool{true, false} {
		a.want(204, "", a.admin(), "PUT", "/"+id+"/hand", fmt.Sprintf(`{"device":"%s","raised":%v}`, device, raised))
	}
	set := a.media.called("UpdateParticipant")
	if len(set) != 2 || set[0]["identity"] != who {
		t.Fatalf("set: %v", set)
	}
	first, second := set[0]["attributes"].(map[string]any)["hand"], set[1]["attributes"].(map[string]any)["hand"]
	if _, err := time.Parse(time.RFC3339Nano, first.(string)); err != nil || second != "" {
		t.Fatalf("hand: %v then %v", first, second)
	}
}

func TestOnlySignalingPassesTheProxy(t *testing.T) {
	a := newAPI(t)
	id := a.create(a.admin(), `{}`)
	token := a.want(200, "", a.admin(), "POST", "/"+id+"/join", `{"device":"`+device+`"}`)["token"].(string)

	w := a.signal("/rtc/v1/validate", token)
	if w.Code != 200 || w.Body != "success" {
		t.Fatalf("validate: %d %s", w.Code, w.Body)
	}
	if h := w.Header.Values("Access-Control-Allow-Origin"); len(h) != 0 {
		t.Fatalf("LiveKit's CORS headers passed on: %v", h)
	}
	if got, want := a.media.seen, []string{"/rtc/v1/validate?access_token=" + token + "&sdk=js"}; !slices.Equal(got, want) {
		t.Fatalf("reached LiveKit: %v", got)
	}
	for _, path := range []string{"/twirp/livekit.RoomService/ListRooms", "/", "/rtcx", "/rtc/../twirp/livekit.RoomService/ListRooms"} {
		if w := a.signal(path, token); w.Code == 200 {
			t.Errorf("%s passed", path)
		}
	}
	forged, _ := jwt.NewWithClaims(jwt.SigningMethodHS256, claims{Video: map[string]any{"room": id, "roomJoin": true}}).SignedString([]byte("another secret"))
	for name, token := range map[string]string{"none": "", "forged": forged} {
		if w := a.signal("/rtc", token); w.Code != 401 {
			t.Errorf("token %s: %d", name, w.Code)
		}
	}
	if n := len(a.media.seen); n != 1 {
		t.Fatalf("%d requests reached LiveKit", n)
	}
}

func TestADeletedAccountIsPutOut(t *testing.T) {
	a := newAPI(t)
	ayse := a.add("ayse@test.local", true)
	id := a.create(a.admin(), `{}`)
	a.join(a.admin(), id)
	out := a.want(200, "", ayse, "POST", "/"+id+"/join", `{"device":"`+device+`"}`)
	a.media.enter(id, out["identity"].(string))
	if err := a.users.Remove(ayse.ID); err != nil {
		t.Fatal(err)
	}
	a.rooms.AccountRemoved(ayse.ID)
	if left := a.media.called("RemoveParticipant"); len(left) != 1 || left[0]["identity"] != out["identity"] {
		t.Fatalf("put out: %v", left)
	}
	if w := a.signal("/rtc", out["token"].(string)); w.Code != 403 {
		t.Fatalf("signaling of a deleted account: %d", w.Code)
	}
}

func TestWithoutAMediaServer(t *testing.T) {
	gin.SetMode(gin.TestMode)
	router := gin.New()
	var off *meetings.Service
	off.RegisterRoutes(router.Group("/api/v1"), router)
	off.AccountRemoved("u_x")
	w := httptest.NewRecorder()
	router.ServeHTTP(w, httptest.NewRequest("GET", "/api/v1/meetings", nil))
	if w.Code != 200 || !strings.Contains(w.Body.String(), `"available":false`) {
		t.Fatalf("%d %s", w.Code, w.Body)
	}
}

func TestCallsAreForTheirConversation(t *testing.T) {
	a := newAPI(t)
	ayse, guest := a.add("ayse@test.local", false), a.add("misafir@test.local", true)
	id, err := a.rooms.StartCall(guest, "Misafir")
	if err != nil {
		t.Fatal(err)
	}
	a.rooms.SetCalls(func(meeting, user string) (string, bool, bool) { return "c1", meeting == id, user != ayse.ID })

	if got := a.titles(guest); len(got) != 0 {
		t.Fatalf("a call is listed: %q", got)
	}
	if m := a.want(http.StatusOK, "", a.admin(), "GET", "/"+id, "")["meeting"].(map[string]any); m["chat_id"] != "c1" {
		t.Fatalf("shown as %v", m)
	}
	a.join(a.admin(), id)
	a.want(http.StatusNotFound, "meeting_not_found", ayse, "GET", "/"+id, "")
	a.want(http.StatusNotFound, "meeting_not_found", ayse, "POST", "/"+id+"/join", `{"name":"","device":"`+device+`"}`)

	present, err := a.rooms.Present(t.Context(), id)
	if err != nil || len(present) != 1 || !present[a.admin().ID] {
		t.Fatalf("present: %v, %v", present, err)
	}
	if present, err = a.rooms.Present(t.Context(), "nobody-here"); err != nil || len(present) != 0 {
		t.Fatalf("present in an empty room: %v, %v", present, err)
	}
	if err := a.rooms.EndCall(t.Context(), id); err != nil {
		t.Fatal(err)
	}
	a.want(http.StatusNotFound, "meeting_not_found", a.admin(), "GET", "/"+id, "")
	if present, _ = a.rooms.Present(t.Context(), id); len(present) != 0 {
		t.Fatalf("still in it: %v", present)
	}
}

func TestCompaniesMeetByAddressOnly(t *testing.T) {
	a := newAPI(t)
	other := a.stranger("other@beta.test")
	for _, p := range a.want(http.StatusOK, "", a.admin(), "GET", "/people", "")["people"].([]any) {
		if p.(map[string]any)["id"] == other.ID {
			t.Fatal("somebody of another company is offered")
		}
	}
	a.want(http.StatusBadRequest, "bad_request", a.admin(), "POST", "", `{"title":"x","invited":["`+other.ID+`"]}`)

	// With the address they come in, but an admin does not run their meetings.
	id := a.create(other, `{"title":"Beta"}`)
	if strings.Contains(a.join(a.admin(), id).Metadata, `"host":true`) {
		t.Fatal("the admin hosts another company's meeting")
	}
	a.want(http.StatusForbidden, "not_host", a.admin(), "POST", "/"+id+"/end", "")
	mine := a.create(a.add("ayse@test.local", false), `{"title":"Acme"}`)
	if !strings.Contains(a.join(a.admin(), mine).Metadata, `"host":true`) {
		t.Fatal("the admin does not host the company's own meeting")
	}
}

func TestSomebodyPutOutReadsNoFurther(t *testing.T) {
	a := newAPI(t)
	ayse, burak := a.add("ayse@test.local", false), a.add("burak@test.local", false)
	id := a.create(ayse, `{"title":"","invited":["`+burak.ID+`"]}`)
	a.join(ayse, id)
	a.join(burak, id)
	a.want(http.StatusOK, "", burak, "GET", "/"+id+"/messages", "")
	a.want(http.StatusNoContent, "", ayse, "DELETE", "/"+id+"/participants/"+burak.ID+":"+device, "")
	a.want(http.StatusCreated, "", ayse, "POST", "/"+id+"/messages", `{"text":"o gitti"}`)
	a.want(http.StatusForbidden, "not_joined", burak, "GET", "/"+id+"/messages", "")
	a.want(http.StatusNoContent, "", ayse, "POST", "/"+id+"/end", "")
	a.want(http.StatusForbidden, "not_joined", burak, "GET", "/"+id+"/messages", "") // nor afterwards
	a.want(http.StatusOK, "", ayse, "GET", "/"+id+"/messages", "")
}

// With a door that the host opens, an account of one's own is no way around it.
func TestStrangersComeThroughTheDoor(t *testing.T) {
	a := newAPI(t)
	host, mate := a.add("ayse@test.local", false), a.add("burak@test.local", false)
	early, late := a.stranger("early@beta.test"), a.stranger("late@beta.test")
	id := a.create(host, `{"title":"","invited":[]}`)
	a.join(host, id)
	a.join(early, id) // the address is enough while there is no door
	link := a.letIn(host, id, true)
	in := `{"name":"","device":"` + device + `"}`
	a.want(http.StatusForbidden, "door", late, "POST", "/"+id+"/join", in)
	a.join(early, id) // was let in before
	a.join(mate, id)  // a colleague needs no one to open

	// Nor once the link is gone, for a guest who was put out knows the address.
	pass, guest := a.knock(link, "Can")
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	a.guestJoins(pass, id)
	a.want(http.StatusOK, "", host, "PUT", "/"+id+"/guests", `{"on":false}`)
	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id+"/participants/"+guest+":"+device, "")
	a.want(http.StatusForbidden, "door", late, "POST", "/"+id+"/join", in)
}

// The host's company sees who everybody is; people from outside see their own.
func TestEmailsStayInTheCompany(t *testing.T) {
	a := newAPI(t)
	host, mate, other := a.add("ayse@test.local", false), a.add("burak@test.local", false), a.stranger("other@beta.test")
	id := a.create(host, `{"title":"","invited":[]}`)
	for _, u := range []*auth.User{host, mate, other} {
		a.join(u, id)
	}
	for u, want := range map[*auth.User]int{host: 3, mate: 3, other: 1} {
		if got := a.want(http.StatusOK, "", u, "GET", "/"+id+"/emails", "")["emails"].(map[string]any); len(got) != want || got[u.ID] != u.Email {
			t.Errorf("%s sees %v", u.Email, got)
		}
	}
}

func TestMeetingsNobodyIsLeftOfAreDeleted(t *testing.T) {
	a := newAPI(t)
	ayse, can := a.add("ayse@test.local", false), a.add("can@test.local", false)
	alone := a.create(ayse, `{"title":"Yalnız","starts_at":"2030-01-01T10:00:00Z","repeat":"weekly","zone":"Europe/Istanbul"}`)
	together := a.create(ayse, `{"title":"Birlikte","invited":["`+can.ID+`"]}`)
	remove := func(u *auth.User) {
		t.Helper()
		if err := a.users.Remove(u.ID); err != nil {
			t.Fatal(err)
		}
		a.rooms.AccountRemoved(u.ID)
		a.rooms.Forget(u.ID)
	}
	there := func(id string) bool {
		_, err := a.db.Meeting(id)
		return err == nil
	}
	remove(ayse)
	if there(alone) || !there(together) {
		t.Fatalf("alone %v, together %v", there(alone), there(together))
	}
	if plans, err := a.plans.Plans(); err != nil || len(plans) != 0 {
		t.Errorf("plans left: %v %v", plans, err)
	}
	remove(can)
	if there(together) {
		t.Error("a meeting nobody is left of is still there")
	}
}
