package store

import (
	"database/sql"
	"errors"
	"time"

	"uzek.local/control-plane/internal/node"
)

// One-time enrollment keys and blocked nodes (ADR-006); the rest of
// node.Persister.

// inTx runs fn in a transaction.
func (d *DB) inTx(fn func(tx *sql.Tx) error) error {
	tx, err := d.db.Begin()
	if err != nil {
		return err
	}
	if err := fn(tx); err != nil {
		tx.Rollback()
		return err
	}
	return tx.Commit()
}

// BlockNode implements node.Persister.
func (d *DB) BlockNode(b node.BlockedNode) error {
	return d.inTx(func(tx *sql.Tx) error {
		if _, err := tx.Exec(`DELETE FROM nodes WHERE id = ?`, b.NodeID); err != nil {
			return err
		}
		_, err := tx.Exec(`INSERT INTO blocked_nodes (public_key, node_id, hostname, blocked_by, blocked_at)
			VALUES (?, ?, ?, ?, ?)
			ON CONFLICT(public_key) DO UPDATE SET node_id = excluded.node_id, hostname = excluded.hostname,
				blocked_by = excluded.blocked_by, blocked_at = excluded.blocked_at`,
			b.PublicKey, b.NodeID, b.Hostname, b.BlockedBy, toMillis(b.BlockedAt))
		return err
	})
}

// UnblockNode implements node.Persister.
func (d *DB) UnblockNode(publicKey string, restored *node.Node) error {
	return d.inTx(func(tx *sql.Tx) error {
		if _, err := tx.Exec(`DELETE FROM blocked_nodes WHERE public_key = ?`, publicKey); err != nil {
			return err
		}
		if restored == nil {
			return nil
		}
		return saveNode(tx, *restored)
	})
}

// LoadBlockedNodes implements node.Persister.
func (d *DB) LoadBlockedNodes() ([]node.BlockedNode, error) {
	rows, err := d.db.Query(`SELECT public_key, node_id, hostname, blocked_by, blocked_at FROM blocked_nodes`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []node.BlockedNode
	for rows.Next() {
		var b node.BlockedNode
		var at int64
		if err := rows.Scan(&b.PublicKey, &b.NodeID, &b.Hostname, &b.BlockedBy, &at); err != nil {
			return nil, err
		}
		b.ID = node.BlockID(b.PublicKey)
		b.BlockedAt = fromMillis(at)
		out = append(out, b)
	}
	return out, rows.Err()
}

// CreateEnrollmentKey implements node.Persister. It also drops keys that
// expired more than node.KeyHistory ago.
func (d *DB) CreateEnrollmentKey(k node.EnrollmentKey, hash string) error {
	return d.inTx(func(tx *sql.Tx) error {
		if _, err := tx.Exec(`DELETE FROM enrollment_keys WHERE expires_at < ?`,
			toMillis(k.CreatedAt.Add(-node.KeyHistory))); err != nil {
			return err
		}
		_, err := tx.Exec(`INSERT INTO enrollment_keys (id, key_hash, label, created_by, created_at, expires_at)
			VALUES (?, ?, ?, ?, ?, ?)`,
			k.ID, hash, k.Label, k.CreatedBy, toMillis(k.CreatedAt), toMillis(k.ExpiresAt))
		return err
	})
}

const selectKey = `SELECT id, label, created_by, created_at, expires_at, used_at, used_by, revoked_at FROM enrollment_keys `

func scanKey(row interface{ Scan(...any) error }) (node.EnrollmentKey, error) {
	var k node.EnrollmentKey
	var created, expires int64
	var used, revoked sql.NullInt64
	if err := row.Scan(&k.ID, &k.Label, &k.CreatedBy, &created, &expires, &used, &k.UsedBy, &revoked); err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			err = node.ErrKeyNotFound
		}
		return node.EnrollmentKey{}, err
	}
	k.CreatedAt, k.ExpiresAt = fromMillis(created), fromMillis(expires)
	k.UsedAt, k.RevokedAt = timePtr(used), timePtr(revoked)
	return k, nil
}

func timePtr(ms sql.NullInt64) *time.Time {
	if !ms.Valid {
		return nil
	}
	t := fromMillis(ms.Int64)
	return &t
}

// EnrollmentKeys implements node.Persister.
func (d *DB) EnrollmentKeys() ([]node.EnrollmentKey, error) {
	rows, err := d.db.Query(selectKey + `ORDER BY created_at DESC, id`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []node.EnrollmentKey
	for rows.Next() {
		k, err := scanKey(rows)
		if err != nil {
			return nil, err
		}
		out = append(out, k)
	}
	return out, rows.Err()
}

// FindEnrollmentKey implements node.Persister.
func (d *DB) FindEnrollmentKey(hash string) (node.EnrollmentKey, error) {
	return scanKey(d.db.QueryRow(selectKey+`WHERE key_hash = ?`, hash))
}

// RevokeEnrollmentKey implements node.Persister.
func (d *DB) RevokeEnrollmentKey(id string, at time.Time) (k node.EnrollmentKey, err error) {
	err = d.inTx(func(tx *sql.Tx) error {
		if _, err := tx.Exec(`UPDATE enrollment_keys SET revoked_at = ?
			WHERE id = ? AND used_at IS NULL AND revoked_at IS NULL`, toMillis(at), id); err != nil {
			return err
		}
		k, err = scanKey(tx.QueryRow(selectKey+`WHERE id = ?`, id))
		return err
	})
	return k, err
}

// EnrollNode implements node.Persister.
func (d *DB) EnrollNode(n node.Node, keyHash string, now time.Time) error {
	return d.inTx(func(tx *sql.Tx) error {
		res, err := tx.Exec(`UPDATE enrollment_keys SET used_at = ?, used_by = ?
			WHERE key_hash = ? AND used_at IS NULL AND revoked_at IS NULL AND expires_at > ?`,
			toMillis(now), n.ID, keyHash, toMillis(now))
		if err != nil {
			return err
		}
		if used, err := res.RowsAffected(); err != nil {
			return err
		} else if used != 1 {
			return node.ErrKeyNotUsable
		}
		if err := saveNode(tx, n); err != nil {
			return err
		}
		_, err = tx.Exec(`DELETE FROM blocked_nodes WHERE public_key = ?`, n.PublicKey)
		return err
	})
}
