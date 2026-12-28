package meetings_test

import (
	"context"
	"errors"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/meetings"
	"uzek.local/control-plane/internal/recorder"
)

// fake is a recorder that writes a few letters instead of a video.
type fake struct {
	mu   sync.Mutex
	runs []*run
	fail error
}

type run struct {
	options recorder.Options
	once    sync.Once
	done    chan struct{}
	result  recorder.Result
}

func (r *run) Stop()                   { r.end(recorder.EndStopped) }
func (r *run) Done() <-chan struct{}   { return r.done }
func (r *run) Result() recorder.Result { return r.result }

func (r *run) end(why string) {
	r.once.Do(func() {
		r.result = recorder.Result{Length: 90 * time.Second, End: why, Moments: []recorder.Moment{{AtMs: 0, Kind: "camera", Who: "Ayşe"}}}
		close(r.done)
	})
}

func (f *fake) start(_ context.Context, o recorder.Options) (meetings.Running, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.fail != nil {
		return nil, f.fail
	}
	r := &run{options: o, done: make(chan struct{})}
	f.runs = append(f.runs, r)
	return r, os.WriteFile(o.Path, []byte("0123456789"), 0o600)
}

func newRecorded(t *testing.T) (*api, *fake) {
	a, f := newAPI(t), &fake{}
	a.rooms.SetRecorder(f.start)
	a.rooms.SetFreeSpace(1 << 40)
	return a, f
}

func (a *api) switched(u *auth.User, id string, on bool) {
	a.t.Helper()
	body := `{"on":false}`
	if on {
		body = `{"on":true}`
	}
	a.want(http.StatusNoContent, "", u, "POST", "/"+id+"/recording", body)
}

func (a *api) recordings(u *auth.User) []map[string]any {
	a.t.Helper()
	out := []map[string]any{}
	for _, r := range a.want(http.StatusOK, "", u, "GET", "/recordings", "")["recordings"].([]any) {
		out = append(out, r.(map[string]any))
	}
	return out
}

// ended waits until a user's latest recording has.
func (a *api) ended(u *auth.User) map[string]any {
	a.t.Helper()
	for range 200 {
		if all := a.recordings(u); len(all) > 0 && all[0]["end"] != "" {
			return all[0]
		}
		time.Sleep(5 * time.Millisecond)
	}
	a.t.Fatal("the recording does not end")
	return nil
}

func (a *api) open(method, path string, header ...string) *httptest.ResponseRecorder {
	return a.public(method, "/recordings/play/"+path, header...)
}

// public asks without an account.
func (a *api) public(method, path string, header ...string) *httptest.ResponseRecorder {
	req := httptest.NewRequest(method, "/api/v1/meetings"+path, nil)
	for i := 0; i < len(header); i += 2 {
		req.Header.Set(header[i], header[i+1])
	}
	w := httptest.NewRecorder()
	a.router.ServeHTTP(w, req)
	return w
}

func TestAMeetingIsRecordedAndWatched(t *testing.T) {
	a, f := newRecorded(t)
	ayse, guest, burak := a.add("ayse@test.local", false), a.add("misafir@test.local", true), a.add("burak@test.local", false)
	id := a.create(ayse, `{"title":"Haftalık","invited":[]}`)

	const on = `{"on":true}`
	a.want(http.StatusNotFound, "meeting_not_found", ayse, "POST", "/abc-defg-hij/recording", on)
	a.want(http.StatusForbidden, "not_joined", ayse, "POST", "/"+id+"/recording", on)
	a.join(ayse, id)
	a.join(guest, id)
	a.want(http.StatusForbidden, "not_host", guest, "POST", "/"+id+"/recording", on)
	a.want(http.StatusBadRequest, "bad_request", ayse, "POST", "/"+id+"/recording", "{")
	a.switched(ayse, id, true)
	a.switched(ayse, id, true) // twice is once
	if len(f.runs) != 1 {
		t.Fatalf("%d recorders", len(f.runs))
	}
	if m := a.want(http.StatusOK, "", guest, "GET", "/"+id, "")["meeting"].(map[string]any); m["recording"] != true {
		t.Fatalf("the meeting does not say that it is recorded: %v", m)
	}
	token, err := f.runs[0].options.Token()
	if err != nil {
		t.Fatal(err)
	}
	c := parse(t, token)
	if !strings.HasPrefix(c.Subject, "recorder:") || c.Video["room"] != id || c.Video["hidden"] != true ||
		c.Video["recorder"] != true || c.Video["canPublish"] != false || c.Video["canPublishData"] != false {
		t.Fatalf("the recorder gets in as %s with %v", c.Subject, c.Video)
	}
	a.media.enter(id, c.Subject)
	if present, err := a.rooms.Present(t.Context(), id); err != nil || len(present) != 2 {
		t.Fatalf("the recorder counts as somebody: %v, %v", present, err)
	}

	// While it goes on, nobody watches or deletes it.
	rec := a.recordings(ayse)[0]
	path := "/recordings/" + rec["id"].(string)
	if rec["end"] != "" {
		t.Fatalf("already over: %v", rec)
	}
	a.want(http.StatusConflict, "recording", ayse, "POST", path+"/link", "")
	a.want(http.StatusConflict, "recording", ayse, "DELETE", path, "")
	a.join(burak, id) // comes later

	a.switched(ayse, id, false)
	a.switched(ayse, id, false)
	for _, u := range []*auth.User{ayse, guest, burak, a.admin()} {
		rec = a.ended(u)
		if rec["title"] != "Haftalık" || rec["length_ms"] != 90000.0 || rec["size"] != 10.0 || rec["end"] != "stopped" ||
			rec["can_delete"] != (u == ayse || u == a.admin()) {
			t.Fatalf("%s sees %v", u.Email, rec)
		}
	}
	if m := a.want(http.StatusOK, "", guest, "GET", "/"+id, "")["meeting"].(map[string]any); m["recording"] != false {
		t.Fatalf("the meeting still says that it is recorded: %v", m)
	}

	if m := a.want(http.StatusOK, "", guest, "GET", "", "")["meetings"].([]any)[0].(map[string]any); m["recordings"] != 1.0 {
		t.Fatalf("the list does not tell of the recording: %v", m)
	}

	// It outlives the meeting, but is only for those who were in it.
	a.want(http.StatusNoContent, "", ayse, "DELETE", "/"+id, "")
	late := a.add("sonradan@test.local", false)
	if all := a.recordings(late); len(all) != 0 {
		t.Fatalf("somebody who was not there sees %v", all)
	}
	a.want(http.StatusNotFound, "recording_not_found", late, "POST", path+"/link", "")
	a.want(http.StatusNotFound, "recording_not_found", late, "DELETE", path, "")
	a.want(http.StatusForbidden, "not_host", guest, "DELETE", path, "")

	out := a.want(http.StatusOK, "", guest, "POST", path+"/link", "")
	if moments := out["moments"].([]any); len(moments) != 1 {
		t.Fatalf("moments: %v", moments)
	}
	link := out["link"].(string)
	w := a.open("GET", link+"/Haftal%C4%B1k.webm", "Range", "bytes=2-4")
	if w.Code != http.StatusPartialContent || w.Body.String() != "234" || w.Header().Get("Content-Type") != "video/webm" ||
		w.Header().Get("Content-Disposition") != "" {
		t.Fatalf("a part: %d %q %v", w.Code, w.Body, w.Header())
	}
	if w = a.open("GET", link+"/x.webm?download=1"); w.Code != http.StatusOK || w.Header().Get("Content-Disposition") != "attachment" {
		t.Fatalf("a download: %d %v", w.Code, w.Header())
	}
	if w = a.open("GET", link[:len(link)-1]+"/x.webm"); w.Code != http.StatusNotFound {
		t.Fatalf("a changed link opens: %d", w.Code)
	}

	a.want(http.StatusNoContent, "", ayse, "DELETE", path, "")
	if w = a.open("GET", link+"/x.webm"); w.Code != http.StatusNotFound {
		t.Fatalf("a deleted recording opens: %d", w.Code)
	}
	if left, _ := os.ReadDir(a.recorded); len(left) != 0 {
		t.Fatalf("left behind: %v", left)
	}
}

func TestSomebodyPutOutDoesNotWatch(t *testing.T) {
	a, _ := newRecorded(t)
	ayse, burak, cem := a.add("ayse@test.local", false), a.add("burak@test.local", false), a.add("cem@test.local", false)
	id := a.create(ayse, `{"title":"","invited":["`+burak.ID+`","`+cem.ID+`"]}`)
	a.join(ayse, id)
	a.join(burak, id)
	a.join(cem, id)
	a.want(http.StatusNoContent, "", ayse, "DELETE", "/"+id+"/participants/"+burak.ID+":"+device, "") // before
	a.switched(ayse, id, true)
	a.want(http.StatusNoContent, "", ayse, "DELETE", "/"+id+"/participants/"+cem.ID+":"+device, "") // meanwhile
	a.want(http.StatusNoContent, "", ayse, "POST", "/"+id+"/end", "")
	a.switched(ayse, id, false)
	a.ended(ayse)
	for _, u := range []*auth.User{burak, cem} {
		if all := a.recordings(u); len(all) != 0 {
			t.Errorf("%s sees %v", u.Email, all)
		}
	}
}

func TestACallIsRecordedByBothSidesForThemselves(t *testing.T) {
	a, _ := newRecorded(t)
	ayse, burak := a.add("ayse@test.local", false), a.add("burak@test.local", false)
	id, err := a.rooms.StartCall(ayse, "Burak")
	if err != nil {
		t.Fatal(err)
	}
	a.rooms.SetCalls(func(meeting, user string) (string, bool, bool) {
		return "c1", meeting == id, user == ayse.ID || user == burak.ID
	})
	a.join(ayse, id)
	a.join(burak, id)
	a.want(http.StatusNotFound, "meeting_not_found", a.admin(), "POST", "/"+id+"/recording", `{"on":true}`)
	a.switched(burak, id, true)
	a.switched(ayse, id, false)
	if err := a.rooms.EndCall(t.Context(), id); err != nil {
		t.Fatal(err)
	}
	rec := a.ended(burak)
	if rec["can_delete"] != true || rec["call"] != true {
		t.Fatalf("for the one who was called: %v", rec)
	}
	if all := a.recordings(a.admin()); len(all) != 0 {
		t.Fatalf("the admin sees other people's call: %v", all)
	}
	a.want(http.StatusNotFound, "recording_not_found", a.admin(), "DELETE", "/recordings/"+rec["id"].(string), "")
	a.want(http.StatusNoContent, "", ayse, "DELETE", "/recordings/"+rec["id"].(string), "")
}

func TestRecordingsOfAFullCompany(t *testing.T) {
	a, f := newRecorded(t)
	host := a.admin()
	id := a.create(host, `{"title":"","invited":[]}`)
	a.join(host, id)
	full := false
	a.rooms.SetQuotaFull(func(user string) bool { return full && user == host.ID })
	a.switched(host, id, true)
	// What is being recorded counts already.
	if size, err := a.rooms.Stored(companies.Main, []string{host.ID, "nobody"}); err != nil || size != 10 {
		t.Errorf("stored: %d %v", size, err)
	}
	if size, _ := a.rooms.Stored("c_other", []string{host.ID}); size != 0 {
		t.Errorf("stored by nobody: %d", size)
	}
	if f.runs[0].options.Full() {
		t.Error("full at once")
	}
	full = true
	if !f.runs[0].options.Full() {
		t.Error("the recording goes on past the limit")
	}
	a.switched(host, id, false)
	a.want(http.StatusInsufficientStorage, "quota", host, "POST", "/"+id+"/recording", `{"on":true}`)
	if size, _ := a.rooms.Stored(companies.Main, nil); size != 10 {
		t.Errorf("stored afterwards: %d", size)
	}
}

func TestARecordingThatCannotStart(t *testing.T) {
	a, f := newRecorded(t)
	id := a.create(a.admin(), `{"title":"","invited":[]}`)
	a.join(a.admin(), id)
	f.fail = errors.New("no")
	a.want(http.StatusServiceUnavailable, "media_down", a.admin(), "POST", "/"+id+"/recording", `{"on":true}`)
	f.fail = nil
	a.rooms.SetFreeSpace(1 << 30)
	a.want(http.StatusInsufficientStorage, "disk_full", a.admin(), "POST", "/"+id+"/recording", `{"on":true}`)
	if left, _ := os.ReadDir(a.recorded); len(left) != 0 || len(a.recordings(a.admin())) != 0 {
		t.Fatalf("left behind: %v", left)
	}
	a.rooms.SetFreeSpace(1 << 40)
	a.switched(a.admin(), id, true)
	if f.runs[0].options.Full() {
		t.Error("says that the disk is full")
	}
	a.rooms.SetFreeSpace(1 << 30)
	if !f.runs[0].options.Full() {
		t.Error("does not say that the disk is full")
	}
}

func TestClosingSavesARecording(t *testing.T) {
	a, f := newRecorded(t)
	id := a.create(a.admin(), `{"title":"Uzun","invited":[]}`)
	a.join(a.admin(), id)
	a.switched(a.admin(), id, true)
	a.rooms.Close()
	if rec := a.recordings(a.admin())[0]; rec["end"] != "stopped" || f.runs[0].result.End == "" {
		t.Fatalf("not saved: %v", rec)
	}

	// The next start knows it.
	next := a.restart()
	if rec := next.recordings(next.admin()); len(rec) != 1 || rec[0]["title"] != "Uzun" || rec[0]["length_ms"] != 90000.0 {
		t.Fatalf("after a restart: %v", rec)
	}
}

func TestACrashCostsNoRecording(t *testing.T) {
	a, _ := newRecorded(t)
	id := a.create(a.admin(), `{"title":"Uzun","invited":[]}`)
	a.join(a.admin(), id)
	a.switched(a.admin(), id, true)
	rec := a.recordings(a.admin())[0]["id"].(string)

	// The video that the recorder had written so far.
	video, err := os.ReadFile("../recorder/testdata/cut.webm")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(a.recorded, rec+".webm"), video, 0o600); err != nil {
		t.Fatal(err)
	}
	// Another one, of which there is nothing, and a file of somebody else's.
	empty := strings.Repeat("0", 20)
	description, _ := os.ReadFile(filepath.Join(a.recorded, rec+".json"))
	_ = os.WriteFile(filepath.Join(a.recorded, empty+".json"), []byte(strings.Replace(string(description), rec, empty, 1)), 0o600)
	_ = os.WriteFile(filepath.Join(a.recorded, "notlar.json"), []byte("{}"), 0o600)

	next := a.restart()
	all := next.recordings(next.admin())
	if len(all) != 1 || all[0]["id"] != rec || all[0]["end"] != "interrupted" || all[0]["length_ms"] != 1980.0 {
		t.Fatalf("after a crash: %v", all)
	}
	left, _ := os.ReadDir(a.recorded)
	names := []string{}
	for _, e := range left {
		names = append(names, e.Name())
	}
	if want := []string{rec + ".json", rec + ".webm", "notlar.json"}; !slices.Equal(names, want) {
		t.Fatalf("files: %v, want %v", names, want)
	}
}

func TestARecordingStaysWithTheCompany(t *testing.T) {
	a, _ := newRecorded(t)
	add := func(company, name, role string) *auth.User {
		u, err := a.users.Add(auth.NewAccount{Email: name + "@" + company + ".test", Password: "some-password", Company: company, Access: auth.Access{Role: role}})
		if err != nil {
			t.Fatal(err)
		}
		return u
	}
	seen := 0 // by who runs the server
	for _, company := range []string{"c_other", "c_operated"} {
		boss, host := add(company, "boss", auth.RoleCompanyAdmin), add(company, "host", auth.RoleMember)
		id := a.create(host, `{"title":"Gizli","invited":[]}`)
		a.join(host, id)
		a.switched(host, id, true)
		a.switched(host, id, false)
		a.ended(host)
		if all := a.recordings(a.admin()); len(all) != seen {
			t.Errorf("who runs the server sees %v while the host is there", all)
		}
		if err := a.users.Remove(host.ID); err != nil {
			t.Fatal(err)
		}
		if all := a.recordings(boss); len(all) != 1 || all[0]["can_delete"] != true {
			t.Errorf("the company's admin sees %v", all)
		}
		if company == "c_operated" {
			seen++
		}
		if all := a.recordings(a.admin()); len(all) != seen {
			t.Errorf("%s: who runs the server sees %v", company, all)
		}
	}
}

// The recordings of somebody who signed up go when their company does, also
// one that is still being made.
func TestAClosedCompanysRecordingsAreDeleted(t *testing.T) {
	a, _ := newRecorded(t)
	host, other := a.stranger("host@beta.test"), a.admin()
	for _, u := range []*auth.User{host, other} {
		id := a.create(u, `{"title":"","invited":[]}`)
		a.join(u, id)
		a.switched(u, id, true)
		a.switched(u, id, false)
		a.ended(u)
	}
	id := a.create(host, `{"title":"","invited":[]}`)
	a.join(host, id)
	a.switched(host, id, true)
	a.rooms.CompanyClosed("c_other")
	a.rooms.Close()
	if left := a.recordings(host); len(left) != 0 {
		t.Errorf("left: %v", left)
	}
	if left := a.recordings(other); len(left) != 1 {
		t.Errorf("the other company's: %v", left)
	}
	if files, err := os.ReadDir(a.recorded); err != nil || len(files) != 2 {
		t.Errorf("files: %v %v", files, err)
	}
}
