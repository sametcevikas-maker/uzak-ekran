package store

import (
	"database/sql"
	"errors"
	"path/filepath"
	"time"

	"uzek.local/control-plane/internal/meetings"
)

// meetingMigrations is the schema of the meetings file, applied like migrations.
var meetingMigrations = []string{
	`CREATE TABLE meetings (
		id         TEXT PRIMARY KEY,
		title      TEXT NOT NULL,
		host_id    TEXT NOT NULL,
		host_name  TEXT NOT NULL,
		created_at INTEGER NOT NULL,
		starts_at  INTEGER NOT NULL DEFAULT 0,
		ended_at   INTEGER NOT NULL DEFAULT 0
	);
	CREATE TABLE people (
		meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
		user_id    TEXT NOT NULL,
		joined_at  INTEGER NOT NULL DEFAULT 0,
		PRIMARY KEY (meeting_id, user_id)
	);
	CREATE INDEX people_by_user ON people(user_id);
	CREATE TABLE messages (
		id         INTEGER PRIMARY KEY AUTOINCREMENT,
		meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
		user_id    TEXT NOT NULL,
		name       TEXT NOT NULL,
		text       TEXT NOT NULL,
		sent_at    INTEGER NOT NULL
	);
	CREATE INDEX messages_by_meeting ON messages(meeting_id, id);`,
}

// Meetings keeps meetings and their chats (ADR-010). It implements
// meetings.Store.
//
// It is a file of its own next to the control plane's: a control plane from
// before meetings refuses a database with steps it does not know, so a table
// in that one would leave no way back to an older version.
type Meetings struct{ db *sql.DB }

// MeetingsPath is where the meetings are kept when the control plane's state
// is at path.
func MeetingsPath(path string) string { return filepath.Join(filepath.Dir(path), "meetings.db") }

// MeetingRecordingsDir is where the recordings of meetings are.
func MeetingRecordingsDir(path string) string {
	return filepath.Join(filepath.Dir(path), "meeting-recordings")
}

// OpenMeetings opens (creating it if needed) the meetings file at path.
func OpenMeetings(path string) (*Meetings, error) {
	db, err := open(path, meetingMigrations)
	if err != nil {
		return nil, err
	}
	return &Meetings{db: db}, nil
}

// Close closes the file.
func (m *Meetings) Close() error { return m.db.Close() }

// unixMillis is t for a column where 0 is "never".
func unixMillis(t time.Time) int64 {
	if t.IsZero() {
		return 0
	}
	return t.UnixMilli()
}

// CreateMeeting implements meetings.Store.
func (m *Meetings) CreateMeeting(mt meetings.Meeting, invited []string) error {
	return inTx(m.db, func(tx *sql.Tx) error {
		if _, err := tx.Exec(`INSERT INTO meetings (id, title, host_id, host_name, created_at, starts_at) VALUES (?, ?, ?, ?, ?, ?)`,
			mt.ID, mt.Title, mt.HostID, mt.HostName, unixMillis(mt.CreatedAt), unixMillis(mt.StartsAt)); err != nil {
			return err
		}
		for _, user := range append([]string{mt.HostID}, invited...) {
			if _, err := tx.Exec(`INSERT OR IGNORE INTO people (meeting_id, user_id) VALUES (?, ?)`, mt.ID, user); err != nil {
				return err
			}
		}
		return nil
	})
}

const meetingColumns = `m.id, m.title, m.host_id, m.host_name, m.created_at, m.starts_at, m.ended_at`

func scanMeeting(row interface{ Scan(...any) error }) (meetings.Meeting, error) {
	var mt meetings.Meeting
	var created, starts, ended int64
	err := row.Scan(&mt.ID, &mt.Title, &mt.HostID, &mt.HostName, &created, &starts, &ended)
	mt.CreatedAt, mt.StartsAt, mt.EndedAt = fromMillis(created), fromMillis(starts), fromMillis(ended)
	return mt, err
}

// Meeting implements meetings.Store.
func (m *Meetings) Meeting(id string) (meetings.Meeting, error) {
	mt, err := scanMeeting(m.db.QueryRow(`SELECT `+meetingColumns+` FROM meetings m WHERE m.id = ?`, id))
	if errors.Is(err, sql.ErrNoRows) {
		return mt, meetings.ErrNotFound
	}
	return mt, err
}

// MeetingsOf implements meetings.Store.
func (m *Meetings) MeetingsOf(user string, limit int) ([]meetings.Meeting, error) {
	rows, err := m.db.Query(`SELECT `+meetingColumns+` FROM meetings m
		JOIN people p ON p.meeting_id = m.id AND p.user_id = ?
		ORDER BY max(m.created_at, m.starts_at) DESC LIMIT ?`, user, limit)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []meetings.Meeting{}
	for rows.Next() {
		mt, err := scanMeeting(rows)
		if err != nil {
			return nil, err
		}
		out = append(out, mt)
	}
	return out, rows.Err()
}

// ChangeMeeting implements meetings.Store.
func (m *Meetings) ChangeMeeting(mt meetings.Meeting, people []string) error {
	return inTx(m.db, func(tx *sql.Tx) error {
		if _, err := tx.Exec(`UPDATE meetings SET title = ?, starts_at = ?, ended_at = ? WHERE id = ?`,
			mt.Title, unixMillis(mt.StartsAt), unixMillis(mt.EndedAt), mt.ID); err != nil {
			return err
		}
		for _, user := range people {
			if _, err := tx.Exec(`INSERT OR IGNORE INTO people (meeting_id, user_id) VALUES (?, ?)`, mt.ID, user); err != nil {
				return err
			}
		}
		_, err := tx.Exec(`DELETE FROM people WHERE meeting_id = ? AND user_id NOT IN (SELECT value FROM json_each(?))`, mt.ID, mustJSON(people))
		return err
	})
}

// SetEnded implements meetings.Store.
func (m *Meetings) SetEnded(id string, at time.Time) error {
	_, err := m.db.Exec(`UPDATE meetings SET ended_at = ? WHERE id = ?`, unixMillis(at), id)
	return err
}

// DeleteMeeting implements meetings.Store.
func (m *Meetings) DeleteMeeting(id string) error {
	_, err := m.db.Exec(`DELETE FROM meetings WHERE id = ?`, id)
	return err
}

// SetJoined implements meetings.Store.
func (m *Meetings) SetJoined(id, user string, at time.Time) error {
	_, err := m.db.Exec(`INSERT INTO people (meeting_id, user_id, joined_at) VALUES (?, ?, ?)
		ON CONFLICT(meeting_id, user_id) DO UPDATE SET joined_at = excluded.joined_at`, id, user, unixMillis(at))
	return err
}

// Uninvite implements meetings.Store.
func (m *Meetings) Uninvite(id, user string) error {
	_, err := m.db.Exec(`DELETE FROM people WHERE meeting_id = ? AND user_id = ?`, id, user)
	return err
}

// HasJoined implements meetings.Store.
func (m *Meetings) HasJoined(id, user string) (bool, error) {
	var joined int64
	err := m.db.QueryRow(`SELECT joined_at FROM people WHERE meeting_id = ? AND user_id = ?`, id, user).Scan(&joined)
	if errors.Is(err, sql.ErrNoRows) {
		return false, nil
	}
	return joined > 0, err
}

// People implements meetings.Store.
func (m *Meetings) People(id string) ([]string, error) {
	rows, err := m.db.Query(`SELECT user_id FROM people WHERE meeting_id = ?`, id)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []string
	for rows.Next() {
		var user string
		if err := rows.Scan(&user); err != nil {
			return nil, err
		}
		out = append(out, user)
	}
	return out, rows.Err()
}

// AddMessage implements meetings.Store.
func (m *Meetings) AddMessage(id string, msg meetings.Message) (int64, error) {
	res, err := m.db.Exec(`INSERT INTO messages (meeting_id, user_id, name, text, sent_at) VALUES (?, ?, ?, ?, ?)`,
		id, msg.UserID, msg.Name, msg.Text, unixMillis(msg.SentAt))
	if err != nil {
		return 0, err
	}
	return res.LastInsertId()
}

// Messages implements meetings.Store.
func (m *Meetings) Messages(id string, limit int) ([]meetings.Message, error) {
	rows, err := m.db.Query(`SELECT id, user_id, name, text, sent_at FROM (
			SELECT * FROM messages WHERE meeting_id = ? ORDER BY id DESC LIMIT ?
		) ORDER BY id`, id, limit)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []meetings.Message{}
	for rows.Next() {
		var msg meetings.Message
		var sent int64
		if err := rows.Scan(&msg.ID, &msg.UserID, &msg.Name, &msg.Text, &sent); err != nil {
			return nil, err
		}
		msg.SentAt = fromMillis(sent)
		out = append(out, msg)
	}
	return out, rows.Err()
}
