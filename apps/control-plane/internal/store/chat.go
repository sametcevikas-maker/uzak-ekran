package store

import (
	"database/sql"
	"encoding/json"
	"errors"
	"path/filepath"
	"time"

	"uzek.local/control-plane/internal/chat"
)

// chatMigrations is the schema of the chat file, applied like migrations.
var chatMigrations = []string{
	`CREATE TABLE chats (
		id         TEXT PRIMARY KEY,
		is_group   INTEGER NOT NULL,
		title      TEXT NOT NULL,
		created_by TEXT NOT NULL,
		created_at INTEGER NOT NULL,
		-- the two accounts of a conversation that is not a group, in order
		pair       TEXT UNIQUE
	);
	CREATE TABLE members (
		chat_id TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
		user_id TEXT NOT NULL,
		name    TEXT NOT NULL,
		from_id INTEGER NOT NULL DEFAULT 0,
		read_id INTEGER NOT NULL DEFAULT 0,
		gone    INTEGER NOT NULL DEFAULT 0,
		PRIMARY KEY (chat_id, user_id)
	);
	CREATE INDEX members_by_user ON members(user_id);
	CREATE TABLE messages (
		id         INTEGER PRIMARY KEY AUTOINCREMENT,
		chat_id    TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
		user_id    TEXT NOT NULL,
		name       TEXT NOT NULL,
		kind       TEXT NOT NULL,
		text       TEXT NOT NULL,
		files      TEXT,
		call       TEXT,
		event      TEXT,
		sent_at    INTEGER NOT NULL,
		edited_at  INTEGER NOT NULL DEFAULT 0,
		deleted_at INTEGER NOT NULL DEFAULT 0
	);
	CREATE INDEX messages_by_chat ON messages(chat_id, id);
	CREATE INDEX calls ON messages(id) WHERE kind = 'call';
	CREATE TABLE files (
		id          TEXT PRIMARY KEY,
		chat_id     TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
		user_id     TEXT NOT NULL,
		-- 0 until it is sent
		message_id  INTEGER NOT NULL DEFAULT 0,
		name        TEXT NOT NULL,
		type        TEXT NOT NULL,
		size        INTEGER NOT NULL,
		uploaded_at INTEGER NOT NULL
	);
	CREATE INDEX files_by_message ON files(message_id);`,
}

// Chats keeps conversations (ADR-011). It implements chat.Store. Like meetings
// it is a file of its own, so that an older control plane still starts.
type Chats struct{ db *sql.DB }

// ChatPath is where conversations are kept when the control plane's state is
// at path, and ChatFilesDir the files in them.
func ChatPath(path string) string     { return filepath.Join(filepath.Dir(path), "chat.db") }
func ChatFilesDir(path string) string { return filepath.Join(filepath.Dir(path), "chat-files") }

// OpenChats opens (creating it if needed) the chat file at path.
func OpenChats(path string) (*Chats, error) {
	db, err := open(path, chatMigrations)
	if err != nil {
		return nil, err
	}
	return &Chats{db: db}, nil
}

// Close closes the file.
func (c *Chats) Close() error { return c.db.Close() }

func pair(a, b string) string {
	if a > b {
		a, b = b, a
	}
	return a + "|" + b
}

// CreateChat implements chat.Store.
func (c *Chats) CreateChat(ch chat.Chat) error {
	return inTx(c.db, func(tx *sql.Tx) error {
		var key any // NULL for groups
		if !ch.Group {
			key = pair(ch.Members[0].UserID, ch.Members[1].UserID)
		}
		if _, err := tx.Exec(`INSERT INTO chats (id, is_group, title, created_by, created_at, pair) VALUES (?, ?, ?, ?, ?, ?)`,
			ch.ID, ch.Group, ch.Title, ch.CreatedBy, unixMillis(ch.CreatedAt), key); err != nil {
			return err
		}
		for _, m := range ch.Members {
			if err := setMember(tx, ch.ID, m); err != nil {
				return err
			}
		}
		return nil
	})
}

func setMember(e execer, id string, m chat.Member) error {
	_, err := e.Exec(`INSERT INTO members (chat_id, user_id, name, from_id, read_id, gone) VALUES (?, ?, ?, ?, ?, ?)
		ON CONFLICT(chat_id, user_id) DO UPDATE SET name = excluded.name, from_id = excluded.from_id,
			read_id = excluded.read_id, gone = excluded.gone`, id, m.UserID, m.Name, m.From, m.Read, m.Gone)
	return err
}

// SetMember implements chat.Store.
func (c *Chats) SetMember(id string, m chat.Member) error { return setMember(c.db, id, m) }

const chatColumns = `c.id, c.is_group, c.title, c.created_by, c.created_at`

// chats reads conversations, then their people: there is one connection, so
// not both at once.
func (c *Chats) chats(query string, args ...any) ([]chat.Chat, error) {
	rows, err := c.db.Query(query, args...)
	if err != nil {
		return nil, err
	}
	out, err := scanAll(rows, func(ch *chat.Chat) error {
		var created int64
		err := rows.Scan(&ch.ID, &ch.Group, &ch.Title, &ch.CreatedBy, &created)
		ch.CreatedAt = fromMillis(created)
		return err
	})
	for i := range out {
		if err != nil {
			break
		}
		if rows, err = c.db.Query(`SELECT user_id, name, from_id, read_id, gone FROM members WHERE chat_id = ? ORDER BY rowid`, out[i].ID); err != nil {
			break
		}
		out[i].Members, err = scanAll(rows, func(m *chat.Member) error {
			return rows.Scan(&m.UserID, &m.Name, &m.From, &m.Read, &m.Gone)
		})
	}
	return out, err
}

func (c *Chats) one(query string, args ...any) (chat.Chat, error) {
	found, err := c.chats(query, args...)
	if err != nil {
		return chat.Chat{}, err
	}
	if len(found) == 0 {
		return chat.Chat{}, chat.ErrNotFound
	}
	return found[0], nil
}

// Chat implements chat.Store.
func (c *Chats) Chat(id string) (chat.Chat, error) {
	return c.one(`SELECT `+chatColumns+` FROM chats c WHERE c.id = ?`, id)
}

// Between implements chat.Store.
func (c *Chats) Between(a, b string) (chat.Chat, error) {
	return c.one(`SELECT `+chatColumns+` FROM chats c WHERE c.pair = ?`, pair(a, b))
}

// ChatsOf implements chat.Store.
func (c *Chats) ChatsOf(user string) ([]chat.Chat, error) {
	return c.chats(`SELECT `+chatColumns+` FROM chats c JOIN members m ON m.chat_id = c.id AND m.user_id = ? AND m.gone = 0`, user)
}

// ChatsWith implements chat.Store.
func (c *Chats) ChatsWith(user string) ([]chat.Chat, error) {
	return c.chats(`SELECT `+chatColumns+` FROM chats c JOIN members m ON m.chat_id = c.id AND m.user_id = ?`, user)
}

// DeleteChat implements chat.Store. Its members, messages and files go with it.
func (c *Chats) DeleteChat(id string) error {
	_, err := c.db.Exec(`DELETE FROM chats WHERE id = ?`, id)
	return err
}

// FilesOf implements chat.Store.
func (c *Chats) FilesOf(id string) ([]string, error) {
	rows, err := c.db.Query(`SELECT id FROM files WHERE chat_id = ?`, id)
	if err != nil {
		return nil, err
	}
	return scanAll(rows, func(file *string) error { return rows.Scan(file) })
}

// SetTitle implements chat.Store.
func (c *Chats) SetTitle(id, title string) error {
	_, err := c.db.Exec(`UPDATE chats SET title = ? WHERE id = ?`, title, id)
	return err
}

// SetGone implements chat.Store.
func (c *Chats) SetGone(id, user string) error {
	_, err := c.db.Exec(`UPDATE members SET gone = 1 WHERE chat_id = ? AND user_id = ?`, id, user)
	return err
}

// SetRead implements chat.Store.
func (c *Chats) SetRead(id, user string, message int64) error {
	_, err := c.db.Exec(`UPDATE members SET read_id = ? WHERE chat_id = ? AND user_id = ? AND read_id < ?`, message, id, user, message)
	return err
}

// orNull is v as JSON, or NULL when there is none.
func orNull(there bool, v any) any {
	if !there {
		return nil
	}
	return mustJSON(v)
}

// AddMessage implements chat.Store.
func (c *Chats) AddMessage(m chat.Message) (id int64, err error) {
	err = inTx(c.db, func(tx *sql.Tx) error {
		res, err := tx.Exec(`INSERT INTO messages (chat_id, user_id, name, kind, text, files, call, event, sent_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`,
			m.ChatID, m.UserID, m.Name, m.Kind, m.Text,
			orNull(len(m.Files) > 0, m.Files), orNull(m.Call != nil, m.Call), orNull(m.Event != nil, m.Event), unixMillis(m.SentAt))
		if err != nil {
			return err
		}
		if id, err = res.LastInsertId(); err != nil {
			return err
		}
		for _, f := range m.Files {
			if _, err := tx.Exec(`UPDATE files SET message_id = ? WHERE id = ?`, id, f.ID); err != nil {
				return err
			}
		}
		return nil
	})
	return id, err
}

const messageColumns = `id, chat_id, user_id, name, kind, text, files, call, event, sent_at, edited_at, deleted_at`

func scanMessage(row interface{ Scan(...any) error }, m *chat.Message) error {
	var files, call, event sql.NullString
	var sent, edited, deleted int64
	if err := row.Scan(&m.ID, &m.ChatID, &m.UserID, &m.Name, &m.Kind, &m.Text, &files, &call, &event, &sent, &edited, &deleted); err != nil {
		return err
	}
	m.SentAt, m.EditedAt, m.DeletedAt = fromMillis(sent), fromMillis(edited), fromMillis(deleted)
	for _, column := range []struct {
		json sql.NullString
		into any
	}{{files, &m.Files}, {call, &m.Call}, {event, &m.Event}} {
		if column.json.Valid {
			if err := json.Unmarshal([]byte(column.json.String), column.into); err != nil {
				return err
			}
		}
	}
	return nil
}

func (c *Chats) messages(query string, args ...any) ([]chat.Message, error) {
	rows, err := c.db.Query(query, args...)
	if err != nil {
		return nil, err
	}
	return scanAll(rows, func(m *chat.Message) error { return scanMessage(rows, m) })
}

// Message implements chat.Store.
func (c *Chats) Message(id int64) (chat.Message, error) {
	var m chat.Message
	err := scanMessage(c.db.QueryRow(`SELECT `+messageColumns+` FROM messages WHERE id = ?`, id), &m)
	if errors.Is(err, sql.ErrNoRows) {
		err = chat.ErrNotFound
	}
	return m, err
}

// Messages implements chat.Store.
func (c *Chats) Messages(id string, after, before int64, limit int) ([]chat.Message, error) {
	return c.messages(`SELECT `+messageColumns+` FROM (
			SELECT * FROM messages WHERE chat_id = ? AND id > ? AND (? = 0 OR id < ?) ORDER BY id DESC LIMIT ?
		) ORDER BY id`, id, after, before, before, limit)
}

// UpdateMessage implements chat.Store.
func (c *Chats) UpdateMessage(m chat.Message) error {
	_, err := c.db.Exec(`UPDATE messages SET text = ?, files = ?, call = ?, edited_at = ?, deleted_at = ? WHERE id = ?`,
		m.Text, orNull(len(m.Files) > 0, m.Files), orNull(m.Call != nil, m.Call), unixMillis(m.EditedAt), unixMillis(m.DeletedAt), m.ID)
	return err
}

// Unread implements chat.Store.
func (c *Chats) Unread(id, user string, after int64) (n int, err error) {
	err = c.db.QueryRow(`SELECT count(*) FROM messages WHERE chat_id = ? AND id > ? AND user_id != ? AND deleted_at = 0
		AND (kind = 'text' OR kind = 'call' AND call ->> '$.state' IN ('missed', 'canceled'))`, id, after, user).Scan(&n)
	return n, err
}

// OpenCalls implements chat.Store.
func (c *Chats) OpenCalls() ([]chat.Message, error) {
	return c.messages(`SELECT ` + messageColumns + ` FROM messages WHERE kind = 'call' AND call ->> '$.state' IN ('ringing', 'active')`)
}

// AddFile implements chat.Store.
func (c *Chats) AddFile(f chat.File, id, user string, at time.Time) error {
	_, err := c.db.Exec(`INSERT INTO files (id, chat_id, user_id, name, type, size, uploaded_at) VALUES (?, ?, ?, ?, ?, ?, ?)`,
		f.ID, id, user, f.Name, f.Type, f.Size, unixMillis(at))
	return err
}

// File implements chat.Store.
func (c *Chats) File(id string) (f chat.File, in, user string, message int64, err error) {
	err = c.db.QueryRow(`SELECT id, name, type, size, chat_id, user_id, message_id FROM files WHERE id = ?`, id).
		Scan(&f.ID, &f.Name, &f.Type, &f.Size, &in, &user, &message)
	if errors.Is(err, sql.ErrNoRows) {
		err = chat.ErrNotFound
	}
	return f, in, user, message, err
}

// DeleteFile implements chat.Store.
func (c *Chats) DeleteFile(id string) error {
	_, err := c.db.Exec(`DELETE FROM files WHERE id = ?`, id)
	return err
}

// UnsentFiles implements chat.Store.
func (c *Chats) UnsentFiles(before time.Time) ([]string, error) {
	rows, err := c.db.Query(`SELECT id FROM files WHERE message_id = 0 AND uploaded_at < ?`, unixMillis(before))
	if err != nil {
		return nil, err
	}
	return scanAll(rows, func(id *string) error { return rows.Scan(id) })
}

// FilesSizeOf implements chat.Store.
func (c *Chats) FilesSizeOf(users []string) (size int64, err error) {
	ids, err := json.Marshal(users)
	if err != nil {
		return 0, err
	}
	err = c.db.QueryRow(`SELECT coalesce(sum(size), 0) FROM files WHERE chat_id IN
		(SELECT chat_id FROM members WHERE user_id IN (SELECT value FROM json_each(?)))`, string(ids)).Scan(&size)
	return size, err
}

// FilesSize implements chat.Store.
func (c *Chats) FilesSize() (size int64, err error) {
	err = c.db.QueryRow(`SELECT coalesce(sum(size), 0) FROM files`).Scan(&size)
	return size, err
}
