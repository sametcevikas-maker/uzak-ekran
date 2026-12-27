// Package store keeps the control plane's state in an SQLite file (ADR-005).
//
// It implements node.Persister (the node registry, enrollment keys) and the policy engine's
// settings store. Neither package knows SQLite: replacing this package with
// one that talks to PostgreSQL does not touch them.
package store

import (
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"time"

	_ "modernc.org/sqlite" // pure Go SQLite driver (no CGO)

	"uzek.local/control-plane/internal/node"
)

// migrations are applied in order; the number of applied ones is kept in
// PRAGMA user_version. Add new steps at the end, never edit an old one.
var migrations = []string{
	// 1: node registry and settings.
	`CREATE TABLE nodes (
		id            TEXT PRIMARY KEY,
		public_key    TEXT NOT NULL UNIQUE,
		name          TEXT NOT NULL DEFAULT '',
		hostname      TEXT NOT NULL DEFAULT '',
		os            TEXT NOT NULL DEFAULT '',
		arch          TEXT NOT NULL DEFAULT '',
		version       TEXT NOT NULL DEFAULT '',
		endpoints     TEXT NOT NULL DEFAULT '[]',
		derp_region   TEXT NOT NULL DEFAULT '',
		tags          TEXT NOT NULL DEFAULT '[]',
		capabilities  TEXT NOT NULL DEFAULT '[]',
		metadata      TEXT NOT NULL DEFAULT '{}',
		registered_at INTEGER NOT NULL,
		last_seen     INTEGER NOT NULL
	);
	CREATE TABLE settings (
		key        TEXT PRIMARY KEY,
		value      TEXT NOT NULL,
		updated_at INTEGER NOT NULL
	);`,
	// 2: one-time enrollment keys (only their SHA-256) and deleted nodes (ADR-006).
	`CREATE TABLE enrollment_keys (
		id         TEXT PRIMARY KEY,
		key_hash   TEXT NOT NULL UNIQUE,
		label      TEXT NOT NULL DEFAULT '',
		created_by TEXT NOT NULL DEFAULT '',
		created_at INTEGER NOT NULL,
		expires_at INTEGER NOT NULL,
		used_at    INTEGER,
		used_by    TEXT NOT NULL DEFAULT '',
		revoked_at INTEGER
	);
	CREATE TABLE blocked_nodes (
		public_key TEXT PRIMARY KEY,
		node_id    TEXT NOT NULL,
		hostname   TEXT NOT NULL DEFAULT '',
		blocked_by TEXT NOT NULL DEFAULT '',
		blocked_at INTEGER NOT NULL
	);`,
}

// ErrNewerSchema is returned by Open for a database written by a newer
// control plane.
var ErrNewerSchema = errors.New("database schema is newer than this control plane")

// DB is an open store.
type DB struct {
	db   *sql.DB
	path string
}

// Open opens (creating it, with its directory, if needed) the SQLite file at
// path and brings its schema up to date.
func Open(path string) (*DB, error) {
	db, err := open(path, migrations)
	if err != nil {
		return nil, err
	}
	return &DB{db: db, path: path}, nil
}

// open opens the SQLite file at path and applies the steps it does not have.
func open(path string, steps []string) (*sql.DB, error) {
	if path == "" {
		return nil, errors.New("store: empty path")
	}
	if dir := filepath.Dir(path); dir != "." {
		if err := os.MkdirAll(dir, 0o700); err != nil {
			return nil, fmt.Errorf("store: creating %s: %w", dir, err)
		}
	}
	// Holds public keys, policy, panel password hashes and conversations: for its
	// owner only. SQLite gives the -wal and -shm files the mode it finds here.
	f, err := os.OpenFile(path, os.O_CREATE|os.O_RDWR, 0o600)
	if err != nil {
		return nil, fmt.Errorf("store: opening %s: %w", path, err)
	}
	f.Close()
	_ = os.Chmod(path, 0o600) // a file from before; best effort
	// One connection: writes are rare and short, and a single connection
	// cannot hit SQLITE_BUSY against itself.
	dsn := "file:" + filepath.ToSlash(path) +
		"?_pragma=busy_timeout(5000)&_pragma=journal_mode(WAL)&_pragma=synchronous(NORMAL)" +
		"&_pragma=foreign_keys(ON)"
	sqlDB, err := sql.Open("sqlite", dsn)
	if err != nil {
		return nil, fmt.Errorf("store: opening %s: %w", path, err)
	}
	sqlDB.SetMaxOpenConns(1)
	if err := migrate(sqlDB, path, steps); err != nil {
		sqlDB.Close()
		return nil, err
	}
	return sqlDB, nil
}

// Close closes the database.
func (d *DB) Close() error { return d.db.Close() }

// Path is the database file.
func (d *DB) Path() string { return d.path }

func migrate(db *sql.DB, path string, steps []string) error {
	var version int
	if err := db.QueryRow("PRAGMA user_version").Scan(&version); err != nil {
		return fmt.Errorf("store: reading schema version of %s: %w", path, err)
	}
	if version > len(steps) {
		return fmt.Errorf("store: %s has schema version %d, this control plane knows %d: %w",
			path, version, len(steps), ErrNewerSchema)
	}
	for i := version; i < len(steps); i++ {
		tx, err := db.Begin()
		if err != nil {
			return fmt.Errorf("store: migration %d: %w", i+1, err)
		}
		if _, err := tx.Exec(steps[i]); err != nil {
			tx.Rollback()
			return fmt.Errorf("store: migration %d: %w", i+1, err)
		}
		// PRAGMA does not take parameters; i is ours.
		if _, err := tx.Exec(fmt.Sprintf("PRAGMA user_version = %d", i+1)); err != nil {
			tx.Rollback()
			return fmt.Errorf("store: migration %d: %w", i+1, err)
		}
		if err := tx.Commit(); err != nil {
			return fmt.Errorf("store: migration %d: %w", i+1, err)
		}
	}
	return nil
}

// SchemaVersion returns the applied schema version.
func (d *DB) SchemaVersion() (int, error) {
	var v int
	err := d.db.QueryRow("PRAGMA user_version").Scan(&v)
	return v, err
}

func inTx(db *sql.DB, fn func(*sql.Tx) error) error {
	tx, err := db.Begin()
	if err != nil {
		return err
	}
	if err := fn(tx); err != nil {
		tx.Rollback()
		return err
	}
	return tx.Commit()
}

// scanAll reads every row with scan, which fills in one item, and closes rows.
func scanAll[T any](rows *sql.Rows, scan func(*T) error) ([]T, error) {
	defer rows.Close()
	out := []T{}
	for rows.Next() {
		var item T
		if err := scan(&item); err != nil {
			return nil, err
		}
		out = append(out, item)
	}
	return out, rows.Err()
}

func toMillis(t time.Time) int64 { return t.UnixMilli() }

func fromMillis(ms int64) time.Time {
	if ms == 0 {
		return time.Time{}
	}
	return time.UnixMilli(ms)
}

func mustJSON(v any) string {
	b, err := json.Marshal(v)
	if err != nil {
		return "null"
	}
	return string(b)
}

// LoadNodes implements node.Persister.
func (d *DB) LoadNodes() ([]*node.Node, error) {
	rows, err := d.db.Query(`SELECT id, public_key, name, hostname, os, arch, version, endpoints,
		derp_region, tags, capabilities, metadata, registered_at, last_seen FROM nodes ORDER BY id`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []*node.Node
	for rows.Next() {
		var n node.Node
		var endpoints, tags, caps, meta string
		var registered, seen int64
		if err := rows.Scan(&n.ID, &n.PublicKey, &n.Name, &n.Hostname, &n.OS, &n.Arch, &n.Version, &endpoints,
			&n.DERPRegion, &tags, &caps, &meta, &registered, &seen); err != nil {
			return nil, err
		}
		// A column that does not parse is left empty rather than failing the
		// whole start: the node can still enroll again and fill it.
		_ = json.Unmarshal([]byte(endpoints), &n.Endpoints)
		_ = json.Unmarshal([]byte(tags), &n.Tags)
		_ = json.Unmarshal([]byte(caps), &n.Capabilities)
		_ = json.Unmarshal([]byte(meta), &n.Metadata)
		n.RegisteredAt = fromMillis(registered)
		n.LastSeen = fromMillis(seen)
		out = append(out, &n)
	}
	return out, rows.Err()
}

// SaveNode implements node.Persister.
func (d *DB) SaveNode(n node.Node) error { return saveNode(d.db, n) }

type execer interface {
	Exec(query string, args ...any) (sql.Result, error)
}

func saveNode(e execer, n node.Node) error {
	_, err := e.Exec(`INSERT INTO nodes (id, public_key, name, hostname, os, arch, version, endpoints,
			derp_region, tags, capabilities, metadata, registered_at, last_seen)
		VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
		ON CONFLICT(id) DO UPDATE SET
			public_key = excluded.public_key, name = excluded.name, hostname = excluded.hostname,
			os = excluded.os, arch = excluded.arch, version = excluded.version, endpoints = excluded.endpoints,
			derp_region = excluded.derp_region, tags = excluded.tags, capabilities = excluded.capabilities,
			metadata = excluded.metadata, last_seen = excluded.last_seen`,
		n.ID, n.PublicKey, n.Name, n.Hostname, n.OS, n.Arch, n.Version, mustJSON(n.Endpoints),
		n.DERPRegion, mustJSON(n.Tags), mustJSON(n.Capabilities), mustJSON(n.Metadata),
		toMillis(n.RegisteredAt), toMillis(n.LastSeen))
	return err
}

// SaveLastSeen implements node.Persister.
func (d *DB) SaveLastSeen(seen map[string]time.Time) error {
	tx, err := d.db.Begin()
	if err != nil {
		return err
	}
	stmt, err := tx.Prepare(`UPDATE nodes SET last_seen = ? WHERE id = ?`)
	if err != nil {
		tx.Rollback()
		return err
	}
	defer stmt.Close()
	for id, t := range seen {
		if _, err := stmt.Exec(toMillis(t), id); err != nil {
			tx.Rollback()
			return err
		}
	}
	return tx.Commit()
}

// GetSetting returns a saved setting; false when there is none.
func (d *DB) GetSetting(key string) (string, bool, error) {
	var v string
	err := d.db.QueryRow(`SELECT value FROM settings WHERE key = ?`, key).Scan(&v)
	if errors.Is(err, sql.ErrNoRows) {
		return "", false, nil
	}
	if err != nil {
		return "", false, err
	}
	return v, true, nil
}

// SetSetting saves a setting.
func (d *DB) SetSetting(key, value string) error {
	return d.SetSettings(map[string]string{key: value})
}

// SetSettings saves several settings, all or none.
func (d *DB) SetSettings(values map[string]string) error {
	return d.inTx(func(tx *sql.Tx) error {
		for key, value := range values {
			if _, err := tx.Exec(`INSERT INTO settings (key, value, updated_at) VALUES (?, ?, ?)
				ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at`,
				key, value, time.Now().UnixMilli()); err != nil {
				return err
			}
		}
		return nil
	})
}

// DeleteSetting removes a saved setting.
func (d *DB) DeleteSetting(key string) error {
	_, err := d.db.Exec(`DELETE FROM settings WHERE key = ?`, key)
	return err
}
