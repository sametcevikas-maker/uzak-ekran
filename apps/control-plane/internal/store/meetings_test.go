package store

import (
	"errors"
	"path/filepath"
	"testing"
	"time"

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
