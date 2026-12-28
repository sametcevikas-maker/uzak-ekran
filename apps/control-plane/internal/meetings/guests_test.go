package meetings_test

import (
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"testing"
	"time"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/meetings"
)

// outside asks as a browser without an account does.
func (a *api) outside(status int, code, pass, method, path, body string) map[string]any {
	a.t.Helper()
	req := httptest.NewRequest(method, "/api/v1/guests"+path, strings.NewReader(body))
	if pass != "" {
		req.Header.Set("Authorization", "Bearer "+pass)
	}
	w := httptest.NewRecorder()
	a.router.ServeHTTP(w, req)
	out := map[string]any{}
	_ = json.Unmarshal(w.Body.Bytes(), &out)
	if c, _ := out["code"].(string); w.Code != status || c != code {
		a.t.Fatalf("%s %s by a guest: %d %v, want %d %q", method, path, w.Code, out, status, code)
	}
	return out
}

// letIn turns the link for guests on and returns it.
func (a *api) letIn(host *auth.User, id string, waits bool) string {
	a.t.Helper()
	return a.want(http.StatusOK, "", host, "PUT", "/"+id+"/guests", fmt.Sprintf(`{"on":true,"waits":%v}`, waits))["link"].(string)
}

func (a *api) knock(link, name string) (pass, id string) {
	a.t.Helper()
	out := a.outside(http.StatusCreated, "", "", "POST", "/knock", fmt.Sprintf(`{"link":%q,"name":%q}`, link, name))
	if len(out) != 2 { // not the meeting's address: an account could go in with it
		a.t.Fatalf("somebody who waits learns %v", out)
	}
	return out["pass"].(string), out["id"].(string)
}

// waiting returns the names of who waits, as the host sees them.
func (a *api) waiting(host *auth.User, id string) []string {
	a.t.Helper()
	out := []string{}
	for _, w := range a.want(http.StatusOK, "", host, "GET", "/"+id+"/guests", "")["waiting"].([]any) {
		out = append(out, w.(map[string]any)["name"].(string))
	}
	return out
}

func (a *api) guestJoins(pass, id string) claims {
	a.t.Helper()
	out := a.outside(http.StatusOK, "", pass, "POST", "/meetings/"+id+"/join", `{"device":"`+device+`"}`)
	c := parse(a.t, out["token"].(string))
	a.media.enter(id, c.Subject)
	return c
}

// signals tries the connection that carries a room's signaling.
func (a *api) signals(token string) int {
	a.t.Helper()
	res, err := http.Get(a.url + "/livekit/rtc?access_token=" + token)
	if err != nil {
		a.t.Fatal(err)
	}
	res.Body.Close()
	return res.StatusCode
}

func TestAGuestComesInWhenTheHostSaysSo(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id := a.create(host, `{"title":"Teklif görüşmesi"}`)
	a.want(http.StatusOK, "", host, "GET", "/"+id+"/guests", "")
	a.outside(http.StatusNotFound, "no_link", "", "POST", "/look", `{"link":""}`)

	link := a.letIn(host, id, true)
	if len(link) < 32 || strings.Contains(link, id) {
		t.Fatalf("link %q", link)
	}
	seen := a.outside(http.StatusOK, "", "", "POST", "/look", `{"link":"`+link+`"}`)
	if seen["title"] != "Teklif görüşmesi" || seen["started"] != false || seen["secure_url"] != "https://panel.test" || seen["id"] != nil {
		t.Fatalf("looks like %v", seen)
	}
	a.outside(http.StatusBadRequest, "bad_request", "", "POST", "/knock", `{"link":"`+link+`","name":" \u200b. "}`)
	pass, guest := a.knock(link, "Ayşe\u202e  Kaya")
	if got := a.waiting(host, id); !slices.Equal(got, []string{"Ayşe Kaya (misafir)"}) {
		t.Fatalf("waiting: %q", got)
	}
	if v := a.want(http.StatusOK, "", host, "GET", "/"+id, "")["meeting"].(map[string]any); v["waiting"] != 1.0 || v["guest_link"] != true {
		t.Fatalf("the host sees %v", v)
	}

	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != true || strings.Contains(fmt.Sprint(got), id) {
		t.Fatalf("waits: %v", got)
	}
	a.outside(http.StatusUnauthorized, "no_guest", pass, "POST", "/meetings/"+id+"/join", `{"device":"`+device+`"}`)
	a.outside(http.StatusUnauthorized, "no_guest", pass+"x", "GET", "/me", "")

	colleague := a.add("ayse@test.local", false)
	a.want(http.StatusForbidden, "not_host", colleague, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	a.want(http.StatusForbidden, "not_host", colleague, "GET", "/"+id+"/guests", "")
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != false || got["meeting_id"] != id {
		t.Fatalf("let in: %v", got)
	}
	c := a.guestJoins(pass, id)
	if c.Name != "Ayşe Kaya (misafir)" || c.Subject != guest+":"+device || c.Metadata != `{"host":false,"guest":true,"link":true}` {
		t.Fatalf("token: %+v", c)
	}
	if c.Video["room"] != id || c.Video["roomJoin"] != true || c.Video["canPublishData"] != false || len(c.Video) != 3 {
		t.Fatalf("a guest may %v", c.Video)
	}

	// The pass is good for this meeting, also after a restart, and for nothing else.
	b := a.restart()
	b.guestJoins(pass, id)
	other := b.create(host, `{"title":"Başka"}`)
	b.outside(http.StatusNotFound, "meeting_not_found", pass, "POST", "/meetings/"+other+"/join", `{"device":"`+device+`"}`)
	for _, path := range []string{"", "/people", "/" + id, "/" + id + "/messages", "/" + id + "/emails", "/recordings", "/calendar"} {
		req := httptest.NewRequest("GET", "/api/v1/meetings"+path, nil)
		req.Header.Set("Authorization", "Bearer "+pass)
		w := httptest.NewRecorder()
		b.router.ServeHTTP(w, req)
		if w.Code != http.StatusUnauthorized {
			t.Errorf("a guest's pass opens /meetings%s: %d", path, w.Code)
		}
	}
	// Nor does a guest stay in the lists of people with an account.
	if people, err := b.db.People(id); err != nil || slices.Contains(people, guest) {
		t.Fatalf("people: %v %v", people, err)
	}
}

func TestAGuestReadsOnlyWhatIsWrittenSinceTheyCame(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id := a.create(host, `{"title":"Haftalık"}`)
	a.join(host, id)
	a.want(http.StatusCreated, "", host, "POST", "/"+id+"/messages", `{"text":"yalnız aramızda"}`)
	time.Sleep(3 * time.Millisecond)
	pass, guest := a.knock(a.letIn(host, id, true), "Ayşe")
	a.outside(http.StatusUnauthorized, "no_guest", pass, "GET", "/meetings/"+id+"/messages", "")
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	time.Sleep(3 * time.Millisecond)
	a.want(http.StatusCreated, "", host, "POST", "/"+id+"/messages", `{"text":"hoş geldiniz"}`)

	// The name is the one the host let in, whatever the page says.
	sent := a.outside(http.StatusCreated, "", pass, "POST", "/meetings/"+id+"/messages", `{"text":"merhaba","name":"Samet"}`)["message"].(map[string]any)
	if sent["name"] != "Ayşe (misafir)" || sent["user_id"] != guest {
		t.Fatalf("sent: %v", sent)
	}
	var texts []string
	for _, m := range a.outside(http.StatusOK, "", pass, "GET", "/meetings/"+id+"/messages", "")["messages"].([]any) {
		texts = append(texts, m.(map[string]any)["text"].(string))
	}
	if !slices.Equal(texts, []string{"hoş geldiniz", "merhaba"}) {
		t.Fatalf("a guest reads %q", texts)
	}
	for range 29 {
		a.outside(http.StatusCreated, "", pass, "POST", "/meetings/"+id+"/messages", `{"text":"!"}`)
	}
	a.outside(http.StatusTooManyRequests, "too_many", pass, "POST", "/meetings/"+id+"/messages", `{"text":"!"}`)

	a.guestJoins(pass, id)
	a.outside(http.StatusNoContent, "", pass, "PUT", "/meetings/"+id+"/hand", `{"device":"`+device+`","raised":true}`)
	if up := a.media.called("UpdateParticipant"); len(up) != 1 || up[0]["identity"] != guest+":"+device {
		t.Fatalf("hand: %v", up)
	}
	// People with an account learn each other's emails; a guest has none.
	emails := a.want(http.StatusOK, "", host, "GET", "/"+id+"/emails", "")["emails"].(map[string]any)
	if len(emails) != 1 || emails[host.ID] != host.Email {
		t.Fatalf("emails: %v", emails)
	}
	a.want(http.StatusForbidden, "not_joined", a.add("ali@test.local", false), "GET", "/"+id+"/emails", "")
}

func TestWithoutWaitingAGuestComesInOnceSomebodyIsThere(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id := a.create(host, `{"title":"Açık kapı"}`)
	link := a.letIn(host, id, false)
	pass, _ := a.knock(link, "Ayşe")
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != true || got["started"] != false {
		t.Fatalf("before the meeting: %v", got)
	}
	a.media.enter(id, "guest_0011223344556677:"+device) // another guest is not enough
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != true {
		t.Fatalf("with a guest only: %v", got)
	}
	a.join(host, id)
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != false {
		t.Fatalf("with the host: %v", got)
	}
	c := a.guestJoins(pass, id)
	token := a.outside(http.StatusOK, "", pass, "POST", "/meetings/"+id+"/join", `{"device":"`+device+`"}`)["token"].(string)
	if got := a.signals(token); got != http.StatusOK {
		t.Fatalf("signaling: %d", got)
	}

	// Put out, they cannot walk back in with the same link.
	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id+"/participants/"+c.Subject, "")
	if out := a.media.called("RemoveParticipant"); len(out) != 1 || out[0]["identity"] != c.Subject {
		t.Fatalf("put out: %v", out)
	}
	if got := a.signals(token); got != http.StatusForbidden {
		t.Fatalf("signaling after being put out: %d", got)
	}
	a.outside(http.StatusUnauthorized, "no_guest", pass, "GET", "/me", "")
	pass, _ = a.knock(link, "Ayşe")
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != true {
		t.Fatalf("back again: %v", got)
	}
}

func TestTheHostSendsGuestsAway(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id := a.create(host, `{"title":"Teklif"}`)
	link := a.letIn(host, id, true)

	pass, guest := a.knock(link, "Ayşe")
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+guest, `{"admit":false}`)
	a.want(http.StatusNotFound, "not_in_meeting", host, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	a.outside(http.StatusForbidden, "refused", pass, "GET", "/me", "")

	pass, _ = a.knock(link, "Ali")
	a.outside(http.StatusNoContent, "", pass, "DELETE", "/me", "")
	pass, inside := a.knock(link, "Veli")
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+inside, `{"admit":true}`)
	waits, _ := a.knock(link, "Can")
	if got := a.waiting(host, id); !slices.Equal(got, []string{"Can (misafir)"}) {
		t.Fatalf("waiting: %q", got)
	}

	// Without the link nobody new comes in; who is in stays. A new link is another one.
	a.want(http.StatusOK, "", host, "PUT", "/"+id+"/guests", `{"on":false}`)
	a.outside(http.StatusNotFound, "no_link", "", "POST", "/look", `{"link":"`+link+`"}`)
	a.outside(http.StatusUnauthorized, "no_guest", waits, "GET", "/me", "")
	a.guestJoins(pass, id)
	if again := a.letIn(host, id, true); again == link {
		t.Fatal("the old link works again")
	}

	link = a.letIn(host, id, true)
	a.want(http.StatusNoContent, "", host, "POST", "/"+id+"/end", "")
	a.outside(http.StatusUnauthorized, "no_guest", pass, "POST", "/meetings/"+id+"/join", `{"device":"`+device+`"}`)
	a.outside(http.StatusGone, "ended", "", "POST", "/knock", `{"link":"`+link+`","name":"Ayşe"}`)
	if got := a.outside(http.StatusOK, "", "", "POST", "/look", `{"link":"`+link+`"}`); got["ended"] != true {
		t.Fatalf("after the end: %v", got)
	}
	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id, "")
	a.outside(http.StatusNotFound, "no_link", "", "POST", "/look", `{"link":"`+link+`"}`)
	if links, err := a.guests.GuestLinks(); err != nil || len(links) != 0 {
		t.Fatalf("links left: %v %v", links, err)
	}
	if left, err := a.guests.Guests(); err != nil || len(left) != 0 {
		t.Fatalf("guests left: %v %v", left, err)
	}
}

func TestGuestsWhoGoAwayAreForgotten(t *testing.T) {
	a := newAPI(t)
	now := time.Now()
	a.rooms.SetNow(func() time.Time { return now })
	host := a.admin()
	id := a.create(host, `{"title":"Teklif"}`)
	link := a.letIn(host, id, true)
	pass, guest := a.knock(link, "Ayşe")
	now = now.Add(time.Minute)
	a.outside(http.StatusOK, "", pass, "GET", "/me", "") // still there
	now = now.Add(time.Minute)
	if got := a.waiting(host, id); len(got) != 1 {
		t.Fatalf("waiting: %q", got)
	}
	now = now.Add(time.Minute)
	if got := a.waiting(host, id); len(got) != 0 {
		t.Fatalf("waiting: %q", got)
	}
	a.want(http.StatusOK, "", host, "POST", "/"+id+"/guests/"+guest, `{"admit":true}`)
	if got := a.outside(http.StatusOK, "", pass, "GET", "/me", ""); got["waiting"] != false {
		t.Fatalf("let in while away: %v", got)
	}
	now = now.Add(13 * time.Hour)
	a.outside(http.StatusUnauthorized, "no_guest", pass, "GET", "/me", "")
	a.knock(link, "Ali")
	if left, err := a.guests.Guests(); err != nil || len(left) != 0 {
		t.Fatalf("guests left: %v %v", left, err)
	}

	// Nor do their names outlast a restart.
	if err := a.guests.AddGuest(meetings.Guest{ID: "guest_old", Meeting: id, Name: "Eski (misafir)", Admitted: time.Now().Add(-13 * time.Hour)}); err != nil {
		t.Fatal(err)
	}
	a.restart()
	if left, err := a.guests.Guests(); err != nil || len(left) != 0 {
		t.Fatalf("guests left after a restart: %v %v", left, err)
	}
}

func TestOnlySoManyGuestsWait(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id := a.create(host, `{"title":"Teklif"}`)
	link := a.letIn(host, id, true)
	for i := range 20 {
		a.knock(link, fmt.Sprintf("Kişi %d", i))
	}
	a.outside(http.StatusTooManyRequests, "too_many", "", "POST", "/knock", `{"link":"`+link+`","name":"Ayşe"}`)
}

func TestACallHasNoGuests(t *testing.T) {
	a := newAPI(t)
	host := a.admin()
	id, err := a.rooms.StartCall(host, "Arama")
	if err != nil {
		t.Fatal(err)
	}
	a.rooms.SetCalls(func(meeting, user string) (string, bool, bool) { return "chat", meeting == id, user == host.ID })
	a.want(http.StatusNotFound, "meeting_not_found", host, "PUT", "/"+id+"/guests", `{"on":true,"waits":true}`)
}

func TestTheLinkOfADeletedHostOpensNothing(t *testing.T) {
	a := newAPI(t)
	ayse := a.add("ayse@test.local", false)
	id := a.create(ayse, `{"title":"Teklif"}`)
	link := a.letIn(ayse, id, false)
	if err := a.users.Remove(ayse.ID); err != nil {
		t.Fatal(err)
	}
	a.outside(http.StatusNotFound, "no_link", "", "POST", "/look", `{"link":"`+link+`"}`)
	a.outside(http.StatusNotFound, "no_link", "", "POST", "/knock", `{"link":"`+link+`","name":"Ali"}`)
}
