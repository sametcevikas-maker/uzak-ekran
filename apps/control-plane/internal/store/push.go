package store

import (
	"database/sql"
	"errors"
	"path/filepath"

	"uzek.local/control-plane/internal/push"
)

var pushMigrations = []string{
	`CREATE TABLE server_key (
		id          INTEGER PRIMARY KEY CHECK (id = 1),
		private_key BLOB NOT NULL
	);
	CREATE TABLE devices (
		id        TEXT PRIMARY KEY,
		user_id   TEXT NOT NULL,
		address   TEXT NOT NULL,
		key       BLOB NOT NULL,
		auth      BLOB NOT NULL,
		show_text INTEGER NOT NULL,
		seen_at   INTEGER NOT NULL
	);`,
}

// Pushes keeps the devices that get notifications while the panel is closed,
// and the key the server signs them with (ADR-020). It implements push.Store.
// Like Meetings it is a file of its own, so that an older control plane still
// starts.
type Pushes struct{ db *sql.DB }

// PushPath is where they are kept when the control plane's state is at path.
func PushPath(path string) string { return filepath.Join(filepath.Dir(path), "push.db") }

// OpenPushes opens (creating it if needed) the file at path.
func OpenPushes(path string) (*Pushes, error) {
	db, err := open(path, pushMigrations)
	if err != nil {
		return nil, err
	}
	return &Pushes{db: db}, nil
}

// Close closes the file.
func (p *Pushes) Close() error { return p.db.Close() }

// PushKey implements push.Store.
func (p *Pushes) PushKey() ([]byte, error) {
	var key []byte
	err := p.db.QueryRow(`SELECT private_key FROM server_key`).Scan(&key)
	if errors.Is(err, sql.ErrNoRows) {
		return nil, nil
	}
	return key, err
}

// SetPushKey implements push.Store.
func (p *Pushes) SetPushKey(key []byte) error {
	_, err := p.db.Exec(`INSERT INTO server_key (id, private_key) VALUES (1, ?)`, key)
	return err
}

// Devices implements push.Store.
func (p *Pushes) Devices() ([]push.Device, error) {
	rows, err := p.db.Query(`SELECT id, user_id, address, key, auth, show_text, seen_at FROM devices`)
	if err != nil {
		return nil, err
	}
	return scanAll(rows, func(d *push.Device) error {
		var seen int64
		err := rows.Scan(&d.ID, &d.User, &d.Address, &d.Key, &d.Auth, &d.Text, &seen)
		d.SeenAt = fromMillis(seen)
		return err
	})
}

// SetDevice implements push.Store.
func (p *Pushes) SetDevice(d push.Device) error {
	_, err := p.db.Exec(`INSERT OR REPLACE INTO devices (id, user_id, address, key, auth, show_text, seen_at) VALUES (?, ?, ?, ?, ?, ?, ?)`,
		d.ID, d.User, d.Address, d.Key, d.Auth, d.Text, unixMillis(d.SeenAt))
	return err
}

// DeleteDevice implements push.Store.
func (p *Pushes) DeleteDevice(id string) error {
	_, err := p.db.Exec(`DELETE FROM devices WHERE id = ?`, id)
	return err
}
