package calendar

import (
	"fmt"
	"slices"
	"strings"
	"testing"
	"time"
)

func at(s string) time.Time {
	t, err := time.Parse(time.RFC3339, s)
	if err != nil {
		panic(err)
	}
	return t
}

func check(t *testing.T, p Plan) Plan {
	t.Helper()
	p, err := p.Check()
	if err != nil {
		t.Fatal(err)
	}
	return p
}

// shown is the first n starts from a time on, by the clock of the plan.
func shown(p Plan, from string, n int) string {
	var out []string
	for _, t := range p.Between(at(from), at(from).AddDate(3, 0, 0)) {
		if out = append(out, t.In(p.location()).Format("Mon 2006-01-02 15:04")); len(out) == n {
			break
		}
	}
	return strings.Join(out, ", ")
}

func TestWhenItTakesPlace(t *testing.T) {
	for name, c := range map[string]struct {
		plan Plan
		from string
		want string
	}{
		"once": {
			Plan{Start: at("2026-12-28T07:00:00Z")}, "2026-12-01T00:00:00Z",
			"Mon 2026-12-28 07:00",
		},
		"working days": {
			Plan{Start: at("2026-12-31T06:00:00Z"), Zone: "Europe/Istanbul", Repeat: Weekly, Days: []int{5, 1, 2, 3, 4, 5}}, "2026-12-01T00:00:00Z",
			"Thu 2026-12-31 09:00, Fri 2027-01-01 09:00, Mon 2027-01-04 09:00",
		},
		"every other week, counted from Monday": {
			Plan{Start: at("2026-12-30T07:00:00Z"), Zone: "Europe/Istanbul", Repeat: Weekly, Every: 2, Days: []int{1, 3}}, "2026-12-01T00:00:00Z",
			"Wed 2026-12-30 10:00, Mon 2027-01-11 10:00, Wed 2027-01-13 10:00, Mon 2027-01-25 10:00",
		},
		"the day it was planned on is not one of its days": {
			Plan{Start: at("2026-12-30T07:00:00Z"), Zone: "Europe/Istanbul", Repeat: Weekly, Days: []int{2}}, "2026-12-01T00:00:00Z",
			"Tue 2027-01-05 10:00, Tue 2027-01-12 10:00",
		},
		"just after midnight, which is yesterday in UTC": {
			Plan{Start: at("2026-12-27T21:30:00Z"), Zone: "Europe/Istanbul", Repeat: Weekly}, "2026-12-01T00:00:00Z",
			"Mon 2026-12-28 00:30, Mon 2027-01-04 00:30",
		},
		"the 31st": {
			Plan{Start: at("2026-12-31T07:00:00Z"), Zone: "Europe/Istanbul", Repeat: Monthly}, "2026-12-01T00:00:00Z",
			"Thu 2026-12-31 10:00, Sun 2027-01-31 10:00, Sun 2027-02-28 10:00, Wed 2027-03-31 10:00, Fri 2027-04-30 10:00",
		},
		"the clock stays what it is in spring": {
			Plan{Start: at("2027-03-27T08:00:00Z"), Zone: "Europe/Berlin", Repeat: Daily}, "2027-01-01T00:00:00Z",
			"Sat 2027-03-27 09:00, Sun 2027-03-28 09:00, Mon 2027-03-29 09:00",
		},
		"until a day, which counts": {
			Plan{Start: at("2026-12-30T21:30:00Z"), Zone: "Europe/Istanbul", Repeat: Daily, Until: "2027-01-01"}, "2026-12-01T00:00:00Z",
			"Thu 2026-12-31 00:30, Fri 2027-01-01 00:30",
		},
		"one that is on counts": {
			Plan{Start: at("2026-12-28T07:00:00Z"), Minutes: 90, Repeat: Daily, Until: "2026-12-29"}, "2026-12-28T08:29:00Z",
			"Mon 2026-12-28 07:00, Tue 2026-12-29 07:00",
		},
	} {
		if got := shown(check(t, c.plan), c.from, max(3, strings.Count(c.want, ",")+1)); !strings.HasPrefix(got+", ", c.want+", ") {
			t.Errorf("%s:\n got %s\nwant %s", name, got, c.want)
		}
	}
}

func TestPlansThatMakeNoSense(t *testing.T) {
	start := at("2026-12-28T07:00:00Z")
	for _, p := range []Plan{
		{},
		{Start: start, Zone: "Mars/Olympus"},
		{Start: start, Zone: "Local"},
		{Start: start, Zone: "../../etc/passwd"},
		{Start: start, Minutes: 1},
		{Start: start, Minutes: 5000},
		{Start: start, Repeat: "hourly"},
		{Start: start, Repeat: Weekly, Days: []int{0}},
		{Start: start, Repeat: Weekly, Days: []int{8}},
		{Start: start, Repeat: Daily, Every: 13},
		{Start: start, Repeat: Daily, Every: -1},
		{Start: start, Repeat: Daily, Until: "tomorrow"},
		{Start: start, Repeat: Daily, Until: "2026-12-27"},
	} {
		if _, err := p.Check(); err == nil {
			t.Errorf("%+v is taken for a plan", p)
		}
	}
}

func TestWhichOneIsNext(t *testing.T) {
	p := check(t, Plan{Start: at("2026-12-28T07:00:00Z"), Repeat: Weekly, Until: "2027-01-11"})
	next := func(now, want string, more bool) {
		t.Helper()
		if got, ok := p.At(at(now)); !got.Equal(at(want)) || ok != more {
			t.Errorf("at %s: %s, %v; want %s", now, got, ok, want)
		}
	}
	next("2026-12-01T00:00:00Z", "2026-12-28T07:00:00Z", true)
	next("2026-12-28T07:59:00Z", "2026-12-28T07:00:00Z", true) // it is on
	next("2026-12-28T08:00:00Z", "2027-01-04T07:00:00Z", true)
	next("2027-02-01T00:00:00Z", "2027-01-11T07:00:00Z", false)

	var err error
	if p, err = p.Skip(at("2027-01-04T07:00:00Z"), true); err != nil {
		t.Fatal(err)
	}
	next("2026-12-28T08:00:00Z", "2027-01-11T07:00:00Z", true)
	if _, err := p.Skip(at("2027-01-05T07:00:00Z"), true); err == nil {
		t.Error("called off one that there is not")
	}
	if p, err = p.Skip(at("2027-01-04T07:00:00Z"), false); err != nil {
		t.Fatal(err)
	}
	next("2026-12-28T08:00:00Z", "2027-01-04T07:00:00Z", true)

	p.Ended = at("2026-12-28T07:20:00Z") // before its time was up
	next("2026-12-28T07:21:00Z", "2027-01-04T07:00:00Z", true)
}

func TestWhatACalendarReads(t *testing.T) {
	weekly := check(t, Plan{Start: at("2026-12-28T07:00:00Z"), Minutes: 45, Zone: "Europe/Istanbul", Repeat: Weekly, Every: 2, Days: []int{1, 4}, Until: "2027-06-30"})
	weekly, err := weekly.Skip(at("2027-01-11T07:00:00Z"), true)
	if err != nil {
		t.Fatal(err)
	}
	b := &strings.Builder{}
	err = Write(b, "Uzak Ekran", []Event{
		{ID: "kfm-qzra-xpt", Title: "Satış; plan, bütçe ve uzun uzun anlatılan gündemin geri kalanı", Host: "Ayşe", Link: "https://panel.test/?toplanti=kfm-qzra-xpt", Plan: weekly, Changed: at("2026-12-27T00:00:00Z")},
		{ID: "aaa-bbbb-ccc", Title: "Bir kez\nEND:VEVENT", Host: "Ali", Plan: check(t, Plan{Start: at("2027-01-02T12:30:00Z")}), Changed: at("2026-12-27T00:00:00Z")},
	}, at("2026-12-27T00:00:00Z"))
	if err != nil {
		t.Fatal(err)
	}
	got := b.String()
	for _, l := range strings.Split(strings.TrimSuffix(got, "\r\n"), "\r\n") {
		if len(l) > 75 || strings.ContainsAny(l, "\r\n") {
			t.Errorf("line %q", l)
		}
	}
	unfolded := strings.ReplaceAll(got, "\r\n ", "")
	for _, want := range []string{
		"BEGIN:VTIMEZONE\r\nTZID:Europe/Istanbul\r\nBEGIN:STANDARD\r\nDTSTART:20160907T000000\r\nTZOFFSETFROM:+0300\r\nTZOFFSETTO:+0300\r\n",
		"DTSTART;TZID=Europe/Istanbul:20261228T100000\r\n",
		"RRULE:FREQ=WEEKLY;INTERVAL=2;UNTIL=20270630T205959Z;WKST=MO;BYDAY=MO,TH\r\n",
		"EXDATE;TZID=Europe/Istanbul:20270111T100000\r\n",
		"DURATION:PT45M\r\n",
		`SUMMARY:Satış\; plan\, bütçe ve uzun uzun anlatılan gündemin geri kalanı` + "\r\n",
		`DESCRIPTION:Yöneten: Ayşe\nKatılmak için: https://panel.test/?toplanti=kfm-qzra-xpt` + "\r\n",
		"DTSTART:20270102T123000Z\r\n",
		`SUMMARY:Bir kez\nEND:VEVENT` + "\r\n",
	} {
		if !strings.Contains(unfolded, want) {
			t.Errorf("missing %q in\n%s", want, unfolded)
		}
	}
	if n := strings.Count(unfolded, "BEGIN:VEVENT\r\n"); n != 2 || strings.Count(unfolded, "\r\nEND:VEVENT\r\n") != 2 {
		t.Errorf("%d events", n)
	}
}

func TestRules(t *testing.T) {
	rule := func(p Plan) string { return check(t, p).rule() }
	start := at("2027-01-30T07:00:00Z")
	got := []string{
		rule(Plan{Start: start, Repeat: Daily}),
		rule(Plan{Start: start, Repeat: Monthly}),
		rule(Plan{Start: at("2027-01-05T07:00:00Z"), Repeat: Monthly, Every: 3}),
	}
	want := []string{"FREQ=DAILY", "FREQ=MONTHLY;BYMONTHDAY=28,29,30;BYSETPOS=-1", "FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=5"}
	if !slices.Equal(got, want) {
		t.Errorf("%s", fmt.Sprintf("%q", got))
	}
}
