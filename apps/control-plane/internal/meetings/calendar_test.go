package meetings_test

import (
	"fmt"
	"net/http"
	"slices"
	"strings"
	"testing"
	"time"

	"uzek.local/control-plane/internal/auth"
)

// at sets the clock of the control plane.
func (a *api) at(now string) {
	a.t.Helper()
	t, err := time.Parse(time.RFC3339, now)
	if err != nil {
		a.t.Fatal(err)
	}
	a.rooms.SetNow(func() time.Time { return t })
}

// starts is when each meeting in a person's list is on, or next.
func (a *api) starts(u *auth.User) []string {
	a.t.Helper()
	var out []string
	for _, m := range a.want(http.StatusOK, "", u, "GET", "", "")["meetings"].([]any) {
		m := m.(map[string]any)
		out = append(out, fmt.Sprint(m["title"], " ", m["starts_at"]))
	}
	return out
}

func (a *api) held(u *auth.User, from, to string) []string {
	a.t.Helper()
	found := a.want(http.StatusOK, "", u, "GET", "/calendar?from="+from+"&to="+to, "")
	titles := map[any]any{}
	for _, m := range found["meetings"].([]any) {
		titles[m.(map[string]any)["id"]] = m.(map[string]any)["title"]
	}
	var out []string
	for _, o := range found["occurrences"].([]any) {
		o := o.(map[string]any)
		out = append(out, fmt.Sprint(titles[o["meeting_id"]], " ", o["starts_at"]))
	}
	return out
}

const weekly = `"starts_at":"2027-01-04T07:00:00Z","minutes":30,"zone":"Europe/Istanbul","repeat":"weekly","days":[1]`

func TestAMeetingEveryWeek(t *testing.T) {
	a := newAPI(t)
	a.at("2027-01-01T00:00:00Z")
	host, ayse := a.admin(), a.add("ayse@test.local", true)
	id := a.create(host, `{"title":"Haftalık","invited":["`+ayse.ID+`"],`+weekly+`}`)
	a.create(host, `{"title":"Tek","starts_at":"2027-01-06T12:00:00Z"}`)

	expect := func(what string, got []string, want ...string) {
		t.Helper()
		if !slices.Equal(got, want) {
			t.Errorf("%s:\n got %q\nwant %q", what, got, want)
		}
	}
	expect("list", a.starts(host), "Tek 2027-01-06T12:00:00Z", "Haftalık 2027-01-04T07:00:00Z")
	expect("the two weeks", a.held(host, "2027-01-04T00:00:00Z", "2027-01-18T00:00:00Z"),
		"Haftalık 2027-01-04T07:00:00Z", "Tek 2027-01-06T12:00:00Z", "Haftalık 2027-01-11T07:00:00Z")
	expect("invited", a.held(ayse, "2027-01-04T00:00:00Z", "2027-01-11T00:00:00Z"), "Haftalık 2027-01-04T07:00:00Z")

	// Next week's is called off.
	a.at("2027-01-04T07:10:00Z")
	a.want(http.StatusForbidden, "not_host", ayse, "PUT", "/"+id+"/skipped", `{"at":"2027-01-11T07:00:00Z","skipped":true}`)
	a.want(http.StatusBadRequest, "bad_request", host, "PUT", "/"+id+"/skipped", `{"at":"2027-01-12T07:00:00Z","skipped":true}`)
	a.want(http.StatusNoContent, "", host, "PUT", "/"+id+"/skipped", `{"at":"2027-01-11T07:00:00Z","skipped":true}`)
	expect("while it is on", a.starts(ayse), "Haftalık 2027-01-04T07:00:00Z")

	// The host puts somebody out and ends it early. It goes on another week.
	a.media.enter(id, host.ID+":"+device, ayse.ID+":"+device)
	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id+"/participants/"+ayse.ID+":"+device, "")
	a.want(http.StatusForbidden, "removed", ayse, "POST", "/"+id+"/join", `{"name":"Ayşe","device":"`+device+`"}`)
	a.want(http.StatusNoContent, "", host, "POST", "/"+id+"/end", "")
	expect("after its end", a.starts(ayse), "Haftalık 2027-01-18T07:00:00Z")
	a = a.restart()
	a.at("2027-01-18T06:50:00Z")
	expect("after a restart", a.starts(ayse), "Haftalık 2027-01-18T07:00:00Z")
	a.want(http.StatusOK, "", ayse, "POST", "/"+id+"/join", `{"name":"Ayşe","device":"`+device+`"}`)

	// It moves to Tuesdays and ends: the last end is one for good.
	a.want(http.StatusForbidden, "not_host", ayse, "PUT", "/"+id, `{"title":"x",`+weekly+`}`)
	moved := a.want(http.StatusOK, "", host, "PUT", "/"+id, `{"title":"Salı","invited":[],"starts_at":"2027-01-19T08:00:00Z","minutes":45,"zone":"Europe/Istanbul","repeat":"weekly","days":[2],"until":"2027-01-26"}`)["meeting"].(map[string]any)
	if plan := moved["plan"].(map[string]any); moved["title"] != "Salı" || plan["minutes"] != 45.0 || plan["until"] != "2027-01-26" || plan["first_at"] != "2027-01-19T08:00:00Z" {
		t.Errorf("changed to %v", moved)
	}
	expect("no longer invited", a.starts(ayse))
	expect("times after the change", a.held(host, "2027-01-01T00:00:00Z", "2027-02-20T00:00:00Z"),
		"Tek 2027-01-06T12:00:00Z", "Salı 2027-01-19T08:00:00Z", "Salı 2027-01-26T08:00:00Z")
	a.at("2027-01-26T08:10:00Z")
	a.media.enter(id, host.ID+":"+device)
	a.want(http.StatusNoContent, "", host, "POST", "/"+id+"/end", "")
	a.want(http.StatusGone, "ended", ayse, "POST", "/"+id+"/join", `{"name":"Ayşe","device":"`+device+`"}`)

	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id, "")
	expect("deleted", a.held(host, "2027-01-08T00:00:00Z", "2027-02-20T00:00:00Z"))
}

func TestSomebodyPutOutComesBackNextWeek(t *testing.T) {
	a := newAPI(t)
	a.at("2027-01-04T07:10:00Z")
	host, ayse := a.admin(), a.add("ayse@test.local", true)
	id := a.create(host, `{"title":"Haftalık",`+weekly+`}`)
	a.media.enter(id, host.ID+":"+device, ayse.ID+":"+device)
	a.want(http.StatusNoContent, "", host, "DELETE", "/"+id+"/participants/"+ayse.ID+":"+device, "")
	body := `{"name":"Ayşe","device":"` + device + `"}`
	a.at("2027-01-11T06:40:00Z")
	a.want(http.StatusForbidden, "removed", ayse, "POST", "/"+id+"/join", body)
	a.at("2027-01-11T06:46:00Z")
	a.want(http.StatusOK, "", ayse, "POST", "/"+id+"/join", body)
}

func TestSomebodyPutOutBeforeItStartsStaysOut(t *testing.T) {
	a := newAPI(t)
	a.at("2027-01-04T06:50:00Z") // ten minutes early
	host, ayse := a.admin(), a.add("ayse@test.local", true)
	id := a.create(host, `{"title":"Haftalık","until":"2027-01-11",`+weekly+`}`)
	a.media.enter(id, host.ID+":"+device, ayse.ID+":"+device)
	putOut := func() {
		a.want(http.StatusNoContent, "", host, "DELETE", "/"+id+"/participants/"+ayse.ID+":"+device, "")
	}
	body := `{"name":"Ayşe","device":"` + device + `"}`
	putOut()
	a.want(http.StatusForbidden, "removed", ayse, "POST", "/"+id+"/join", body)
	a.at("2027-01-04T07:10:00Z")
	a.want(http.StatusForbidden, "removed", ayse, "POST", "/"+id+"/join", body)
	a.at("2027-01-11T06:50:00Z")
	a.want(http.StatusOK, "", ayse, "POST", "/"+id+"/join", body)

	// There is no time after this one.
	putOut()
	a.at("2027-01-11T07:20:00Z")
	a.want(http.StatusForbidden, "removed", ayse, "POST", "/"+id+"/join", body)
}

func TestMeetingsFromBeforeThereWasACalendar(t *testing.T) {
	a := newAPI(t)
	a.at("2027-01-01T00:00:00Z")
	id := a.create(a.admin(), `{"title":"Eski","starts_at":"2027-01-04T07:00:00Z"}`)
	if err := a.plans.DeletePlan(id); err != nil {
		t.Fatal(err)
	}
	a = a.restart()
	if got := a.held(a.admin(), "2027-01-04T07:59:00Z", "2027-01-05T00:00:00Z"); !slices.Equal(got, []string{"Eski 2027-01-04T07:00:00Z"}) {
		t.Fatalf("%q", got)
	}
}

func TestBadPlans(t *testing.T) {
	a := newAPI(t)
	id := a.create(a.admin(), `{"title":"x",`+weekly+`}`)
	for _, body := range []string{
		`{"title":"x","starts_at":"2027-01-04T07:00:00Z","repeat":"hourly"}`,
		`{"title":"x","starts_at":"2027-01-04T07:00:00Z","zone":"Mars"}`,
		`{"title":"x","starts_at":"2027-01-04T07:00:00Z","repeat":"daily","until":"2027-01-01"}`,
		`{"title":"x","starts_at":"2027-01-04T07:00:00Z","invited":["u_nobody"]}`,
	} {
		a.want(http.StatusBadRequest, "bad_request", a.admin(), "POST", "", body)
		a.want(http.StatusBadRequest, "bad_request", a.admin(), "PUT", "/"+id, body)
	}
	a.want(http.StatusBadRequest, "bad_request", a.admin(), "PUT", "/"+id, `{"title":"x"}`) // no time
	for _, query := range []string{"", "?from=2027-01-01T00:00:00Z", "?from=2027-01-02T00:00:00Z&to=2027-01-01T00:00:00Z", "?from=2027-01-01T00:00:00Z&to=2028-01-01T00:00:00Z"} {
		a.want(http.StatusBadRequest, "bad_request", a.admin(), "GET", "/calendar"+query, "")
	}
}

func TestOtherCalendars(t *testing.T) {
	a := newAPI(t)
	a.at("2027-01-01T00:00:00Z")
	host, ayse := a.admin(), a.add("ayse@test.local", true)
	id := a.create(host, `{"title":"Haftalık","invited":["`+ayse.ID+`"],`+weekly+`}`)
	a.create(host, `{"title":"Çok eski","invited":["`+ayse.ID+`"],"starts_at":"2026-06-01T07:00:00Z"}`)
	a.create(host, `{"title":"Başkasının","starts_at":"2027-01-05T07:00:00Z"}`)

	link := a.want(http.StatusOK, "", ayse, "POST", "/"+id+"/ics", "")["link"].(string)
	one := a.public("GET", "/ics/"+link+"/Haftal%C4%B1k.ics")
	if one.Code != http.StatusOK || !strings.HasPrefix(one.Header().Get("Content-Type"), "text/calendar") ||
		!strings.Contains(one.Body.String(), "RRULE:FREQ=WEEKLY;WKST=MO;BYDAY=MO\r\n") || !strings.Contains(one.Body.String(), "URL:https://panel.test/?toplanti="+id+"\r\n") {
		t.Fatalf("%d %v\n%s", one.Code, one.Header(), one.Body)
	}
	if got := a.public("GET", "/ics/"+id+".zzzz.x/a.ics").Code; got != http.StatusNotFound {
		t.Errorf("a made-up link: %d", got)
	}

	token := func(method, body string) string {
		t.Helper()
		return a.want(http.StatusOK, "", ayse, method, "/feed", body)["token"].(string)
	}
	if got := token("GET", ""); got != "" {
		t.Fatalf("an address nobody asked for: %q", got)
	}
	first := token("POST", `{"on":true}`)
	if token("GET", "") != first {
		t.Fatal("the address is not shown again")
	}
	all := a.public("GET", "/feed/"+first+"/uzak-ekran.ics")
	if text := all.Body.String(); all.Code != http.StatusOK || strings.Count(text, "BEGIN:VEVENT") != 1 || !strings.Contains(text, "SUMMARY:Haftalık\r\n") {
		t.Fatalf("%d\n%s", all.Code, text)
	}
	second := token("POST", `{"on":true}`)
	a = a.restart()
	for address, want := range map[string]int{first: 404, second: 200, "x": 404} {
		if got := a.public("GET", "/feed/"+address+"/uzak-ekran.ics").Code; got != want {
			t.Errorf("%s: %d, want %d", address, got, want)
		}
	}
	a.want(http.StatusOK, "", ayse, "POST", "/feed", `{"on":false}`)
	if got := a.public("GET", "/feed/"+second+"/uzak-ekran.ics").Code; got != http.StatusNotFound {
		t.Errorf("after it was taken away: %d", got)
	}

	// An address dies with its account.
	third := a.want(http.StatusOK, "", ayse, "POST", "/feed", `{"on":true}`)["token"].(string)
	a.rooms.AccountRemoved(ayse.ID)
	if got := a.public("GET", "/feed/"+third+"/uzak-ekran.ics").Code; got != http.StatusNotFound {
		t.Errorf("of a deleted account: %d", got)
	}
}
