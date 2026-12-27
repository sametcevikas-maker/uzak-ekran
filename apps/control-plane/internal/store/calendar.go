package store

import (
	"database/sql"
	"encoding/json"
	"errors"
	"path/filepath"

	"uzek.local/control-plane/internal/calendar"
	"uzek.local/control-plane/internal/meetings"
)

var calendarMigrations = []string{
	`CREATE TABLE plans (
		meeting_id TEXT PRIMARY KEY,
		plan       TEXT NOT NULL
	);
	CREATE TABLE feeds (
		user_id TEXT PRIMARY KEY,
		token   TEXT NOT NULL UNIQUE
	);`,
}

// Calendar keeps when meetings take place, and who may read whose calendar
// (ADR-014). It implements meetings.Calendar. Like Meetings it is a file of its
// own: a control plane from before it reads the others as it always did, and
// shows a meeting that repeats as one that takes place once.
type Calendar struct{ db *sql.DB }

// CalendarPath is where the calendar is kept when the control plane's state is
// at path.
func CalendarPath(path string) string { return filepath.Join(filepath.Dir(path), "calendar.db") }

// OpenCalendar opens (creating it if needed) the calendar file at path.
func OpenCalendar(path string) (*Calendar, error) {
	db, err := open(path, calendarMigrations)
	if err != nil {
		return nil, err
	}
	return &Calendar{db: db}, nil
}

// Close closes the file.
func (c *Calendar) Close() error { return c.db.Close() }

// Plans implements meetings.Calendar.
func (c *Calendar) Plans() (map[string]calendar.Plan, error) {
	rows, err := c.db.Query(`SELECT meeting_id, plan FROM plans`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := map[string]calendar.Plan{}
	for rows.Next() {
		var id, text string
		if err := rows.Scan(&id, &text); err != nil {
			return nil, err
		}
		var p calendar.Plan
		if err := json.Unmarshal([]byte(text), &p); err != nil {
			return nil, err
		}
		out[id] = p
	}
	return out, rows.Err()
}

// SetPlan implements meetings.Calendar.
func (c *Calendar) SetPlan(meeting string, p calendar.Plan) error {
	_, err := c.db.Exec(`INSERT INTO plans (meeting_id, plan) VALUES (?, ?)
		ON CONFLICT(meeting_id) DO UPDATE SET plan = excluded.plan`, meeting, mustJSON(p))
	return err
}

// DeletePlan implements meetings.Calendar.
func (c *Calendar) DeletePlan(meeting string) error {
	_, err := c.db.Exec(`DELETE FROM plans WHERE meeting_id = ?`, meeting)
	return err
}

// Feed implements meetings.Calendar.
func (c *Calendar) Feed(user string) (string, error) {
	var token string
	err := c.db.QueryRow(`SELECT token FROM feeds WHERE user_id = ?`, user).Scan(&token)
	if errors.Is(err, sql.ErrNoRows) {
		return "", nil
	}
	return token, err
}

// SetFeed implements meetings.Calendar.
func (c *Calendar) SetFeed(user, token string) error {
	if token == "" {
		_, err := c.db.Exec(`DELETE FROM feeds WHERE user_id = ?`, user)
		return err
	}
	_, err := c.db.Exec(`INSERT INTO feeds (user_id, token) VALUES (?, ?)
		ON CONFLICT(user_id) DO UPDATE SET token = excluded.token`, user, token)
	return err
}

// FeedOf implements meetings.Calendar.
func (c *Calendar) FeedOf(token string) (string, error) {
	var user string
	err := c.db.QueryRow(`SELECT user_id FROM feeds WHERE token = ?`, token).Scan(&user)
	if errors.Is(err, sql.ErrNoRows) {
		return "", meetings.ErrNoFeed
	}
	return user, err
}
