package store

import (
	"errors"
	"path/filepath"
	"reflect"
	"slices"
	"testing"
	"time"

	"uzek.local/control-plane/internal/calendar"
	"uzek.local/control-plane/internal/meetings"
)

func TestMeetingsRoundTrip(t *testing.T) {
	path := MeetingsPath(filepath.Join(t.TempDir(), "uzek.db"))
	m, err := OpenMeetings(path)
	if err != nil {
		t.Fatal(err)
	}
	now := time.Now().Truncate(time.Millisecond)
	first := meetings.Meeting{ID: "aaa-bbbb-ccc", Title: "Haftalık", HostID: "ali", HostName: "Ali", CreatedAt: now}
	later := meetings.Meeting{ID: "ddd-eeee-fff", Title: "Plan", HostID: "ali", HostName: "Ali", CreatedAt: now.Add(-time.Hour), StartsAt: now.Add(time.Hour)}
	for _, mt := range []meetings.Meeting{first, later} {
		if err := m.CreateMeeting(mt, []string{"veli", "ali"}); err != nil {
			t.Fatal(err)
		}
	}
	if joined, err := m.HasJoined(first.ID, "veli"); joined || err != nil {
		t.Fatalf("invited counts as joined: %v %v", joined, err)
	}
	if err := m.SetJoined(first.ID, "veli", now); err != nil {
		t.Fatal(err)
	}
	for _, text := range []string{"bir", "iki", "üç"} {
		if _, err := m.AddMessage(first.ID, meetings.Message{UserID: "veli", Name: "Veli", Text: text, SentAt: now}); err != nil {
			t.Fatal(err)
		}
	}
	if err := m.SetEnded(first.ID, now); err != nil {
		t.Fatal(err)
	}
	m.Close()

	if m, err = OpenMeetings(path); err != nil {
		t.Fatalf("reopen: %v", err)
	}
	defer m.Close()
	list, err := m.MeetingsOf("veli", 10)
	if err != nil || len(list) != 2 || list[0].ID != later.ID || !list[0].StartsAt.Equal(later.StartsAt) || !list[1].EndedAt.Equal(now) {
		t.Fatalf("MeetingsOf: %+v %v", list, err)
	}
	if list, _ = m.MeetingsOf("someone", 10); len(list) != 0 {
		t.Fatalf("a stranger sees %+v", list)
	}
	if joined, err := m.HasJoined(first.ID, "veli"); !joined || err != nil {
		t.Fatalf("HasJoined: %v %v", joined, err)
	}
	// The newest ones, oldest first.
	if msgs, err := m.Messages(first.ID, 2); err != nil || len(msgs) != 2 || msgs[0].Text != "iki" || msgs[1].Text != "üç" {
		t.Fatalf("Messages: %+v %v", msgs, err)
	}

	if err := m.DeleteMeeting(first.ID); err != nil {
		t.Fatal(err)
	}
	if _, err := m.Meeting(first.ID); !errors.Is(err, meetings.ErrNotFound) {
		t.Fatalf("deleted meeting: %v", err)
	}
	if msgs, _ := m.Messages(first.ID, 10); len(msgs) != 0 {
		t.Fatalf("messages of a deleted meeting: %+v", msgs)
	}
}

func TestChangeMeeting(t *testing.T) {
	m, err := OpenMeetings(filepath.Join(t.TempDir(), "meetings.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer m.Close()
	now := time.Now().Truncate(time.Millisecond)
	mt := meetings.Meeting{ID: "aaa-bbbb-ccc", Title: "Plan", HostID: "ali", HostName: "Ali", CreatedAt: now, StartsAt: now}
	if err := m.CreateMeeting(mt, []string{"veli", "ayse"}); err != nil {
		t.Fatal(err)
	}
	if err := m.SetJoined(mt.ID, "ayse", now); err != nil {
		t.Fatal(err)
	}
	mt.Title, mt.StartsAt = "Yeni", now.Add(time.Hour)
	if err := m.ChangeMeeting(mt, []string{"ali", "ayse", "can"}); err != nil {
		t.Fatal(err)
	}
	if got, err := m.Meeting(mt.ID); err != nil || got.Title != "Yeni" || !got.StartsAt.Equal(mt.StartsAt) {
		t.Fatalf("%+v %v", got, err)
	}
	people, err := m.People(mt.ID)
	slices.Sort(people)
	if err != nil || !slices.Equal(people, []string{"ali", "ayse", "can"}) {
		t.Fatalf("people: %q %v", people, err)
	}
	if joined, _ := m.HasJoined(mt.ID, "ayse"); !joined {
		t.Fatal("forgot that somebody was in it")
	}
}

func TestCalendarRoundTrip(t *testing.T) {
	path := CalendarPath(filepath.Join(t.TempDir(), "uzek.db"))
	c, err := OpenCalendar(path)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := calendar.Plan{Start: time.Date(2027, 1, 4, 7, 0, 0, 0, time.UTC), Zone: "Europe/Istanbul", Repeat: calendar.Weekly}.Check()
	if err != nil {
		t.Fatal(err)
	}
	if plan, err = plan.Skip(plan.Start, true); err != nil {
		t.Fatal(err)
	}
	for _, err := range []error{c.SetPlan("a", calendar.Plan{}), c.SetPlan("a", plan), c.SetPlan("b", plan), c.DeletePlan("b"),
		c.SetFeed("ali", "old"), c.SetFeed("ali", "new"), c.SetFeed("veli", "x"), c.SetFeed("veli", "")} {
		if err != nil {
			t.Fatal(err)
		}
	}
	c.Close()

	if c, err = OpenCalendar(path); err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	if plans, err := c.Plans(); err != nil || len(plans) != 1 || !reflect.DeepEqual(plans["a"], plan) {
		t.Fatalf("Plans: %+v %v\nwant %+v", plans, err, plan)
	}
	for token, user := range map[string]string{"new": "ali", "old": "", "x": "", "": ""} {
		if got, err := c.FeedOf(token); got != user || (user == "") != errors.Is(err, meetings.ErrNoFeed) {
			t.Errorf("FeedOf(%q) = %q, %v", token, got, err)
		}
	}
	if token, err := c.Feed("ali"); token != "new" || err != nil {
		t.Errorf("Feed: %q %v", token, err)
	}
	if token, err := c.Feed("veli"); token != "" || err != nil {
		t.Errorf("Feed after it was taken away: %q %v", token, err)
	}
}
