package store

import (
	"os"
	"path/filepath"
	"slices"
	"testing"
)

func TestBackupOfAnOpenDatabase(t *testing.T) {
	data, to := t.TempDir(), filepath.Join(t.TempDir(), "yedek")
	path := filepath.Join(data, "uzek.db")
	db, err := Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	// Still in the -wal file, which a plain copy of uzek.db would miss.
	if err := db.SetSetting("policy", `{"a":1}`); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(data, "secret.txt"), nil, 0o600); err != nil {
		t.Fatal(err)
	}

	guests, err := OpenGuests(GuestsPath(path))
	if err != nil {
		t.Fatal(err)
	}
	defer guests.Close()

	written, err := Backup(path, to)
	if err != nil || !slices.Equal(written, []string{"guests.db", "uzek.db"}) {
		t.Fatalf("wrote %v: %v", written, err)
	}
	if err := db.SetSetting("policy", `{"a":2}`); err != nil {
		t.Fatalf("the database is in the way of its owner: %v", err)
	}
	info, err := os.Stat(filepath.Join(to, "uzek.db"))
	if err != nil || info.Mode().Perm() != 0o600 {
		t.Errorf("copy: %v %v", info, err)
	}
	copied, err := Open(filepath.Join(to, "uzek.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer copied.Close()
	if v, ok, err := copied.GetSetting("policy"); err != nil || !ok || v != `{"a":1}` {
		t.Errorf("copied setting %q %v %v", v, ok, err)
	}

	if _, err := Backup(path, to); err == nil {
		t.Error("an earlier copy was replaced")
	}
	if _, err := Backup(filepath.Join(data, "missing.db"), to); err == nil {
		t.Error("a missing database was copied")
	}
}
