package store

import (
	"database/sql"
	"path/filepath"

	"uzek.local/control-plane/internal/meetings"
)

var guestMigrations = []string{
	`CREATE TABLE links (
		meeting_id TEXT PRIMARY KEY,
		token      TEXT NOT NULL UNIQUE,
		waits      INTEGER NOT NULL
	);
	CREATE TABLE guests (
		id          TEXT PRIMARY KEY,
		meeting_id  TEXT NOT NULL,
		name        TEXT NOT NULL,
		secret_hash TEXT NOT NULL,
		admitted_at INTEGER NOT NULL
	);`,
}

// Guests keeps the links that let people without an account into meetings, and
// whom they let in (ADR-018). It implements meetings.GuestStore. Like Meetings
// it is a file of its own: a control plane from before it does not know the
// links, and lets nobody in with one.
type Guests struct{ db *sql.DB }

// GuestsPath is where the guests are kept when the control plane's state is at
// path.
func GuestsPath(path string) string { return filepath.Join(filepath.Dir(path), "guests.db") }

// OpenGuests opens (creating it if needed) the guests file at path.
func OpenGuests(path string) (*Guests, error) {
	db, err := open(path, guestMigrations)
	if err != nil {
		return nil, err
	}
	return &Guests{db: db}, nil
}

// Close closes the file.
func (g *Guests) Close() error { return g.db.Close() }

// GuestLinks implements meetings.GuestStore.
func (g *Guests) GuestLinks() ([]meetings.GuestLink, error) {
	rows, err := g.db.Query(`SELECT meeting_id, token, waits FROM links`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []meetings.GuestLink
	for rows.Next() {
		var l meetings.GuestLink
		if err := rows.Scan(&l.Meeting, &l.Token, &l.Waits); err != nil {
			return nil, err
		}
		out = append(out, l)
	}
	return out, rows.Err()
}

// SetGuestLink implements meetings.GuestStore.
func (g *Guests) SetGuestLink(l meetings.GuestLink) error {
	_, err := g.db.Exec(`INSERT INTO links (meeting_id, token, waits) VALUES (?, ?, ?)
		ON CONFLICT(meeting_id) DO UPDATE SET token = excluded.token, waits = excluded.waits`, l.Meeting, l.Token, l.Waits)
	return err
}

// DeleteGuestLink implements meetings.GuestStore.
func (g *Guests) DeleteGuestLink(meeting string) error {
	_, err := g.db.Exec(`DELETE FROM links WHERE meeting_id = ?`, meeting)
	return err
}

// Guests implements meetings.GuestStore.
func (g *Guests) Guests() ([]meetings.Guest, error) {
	rows, err := g.db.Query(`SELECT id, meeting_id, name, secret_hash, admitted_at FROM guests`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []meetings.Guest
	for rows.Next() {
		var guest meetings.Guest
		var admitted int64
		if err := rows.Scan(&guest.ID, &guest.Meeting, &guest.Name, &guest.SecretHash, &admitted); err != nil {
			return nil, err
		}
		guest.Admitted = fromMillis(admitted)
		out = append(out, guest)
	}
	return out, rows.Err()
}

// AddGuest implements meetings.GuestStore.
func (g *Guests) AddGuest(guest meetings.Guest) error {
	_, err := g.db.Exec(`INSERT INTO guests (id, meeting_id, name, secret_hash, admitted_at) VALUES (?, ?, ?, ?, ?)`,
		guest.ID, guest.Meeting, guest.Name, guest.SecretHash, unixMillis(guest.Admitted))
	return err
}

// DeleteGuests implements meetings.GuestStore.
func (g *Guests) DeleteGuests(ids []string) error {
	_, err := g.db.Exec(`DELETE FROM guests WHERE id IN (SELECT value FROM json_each(?))`, mustJSON(ids))
	return err
}
