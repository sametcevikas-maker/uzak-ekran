package store

import (
	"database/sql"
	"fmt"
	"os"
	"path/filepath"
)

// Backup copies the database at path and every other one next to it (*.db:
// meetings, calendar, chat, guests, push) into the directory dir, each as it is at one
// moment, also while a control plane is using them. A file that is already in
// dir is not replaced. It returns the names it wrote.
func Backup(path, dir string) ([]string, error) {
	if _, err := os.Stat(path); err != nil {
		return nil, fmt.Errorf("store: %w", err)
	}
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, fmt.Errorf("store: creating %s: %w", dir, err)
	}
	files, err := os.ReadDir(filepath.Dir(path))
	if err != nil {
		return nil, fmt.Errorf("store: %w", err)
	}
	var written []string
	for _, f := range files {
		name := f.Name()
		if f.IsDir() || name != filepath.Base(path) && filepath.Ext(name) != ".db" {
			continue
		}
		if err := backup(filepath.Join(filepath.Dir(path), name), filepath.Join(dir, name)); err != nil {
			return written, fmt.Errorf("store: copying %s: %w", name, err)
		}
		written = append(written, name)
	}
	return written, nil
}

func backup(from, to string) error {
	// Made first, so that it gets this mode: SQLite accepts an empty file.
	f, err := os.OpenFile(to, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	f.Close()
	db, err := sql.Open("sqlite", "file:"+filepath.ToSlash(from)+"?_pragma=busy_timeout(5000)")
	if err != nil {
		return err
	}
	defer db.Close()
	_, err = db.Exec("VACUUM INTO ?", to)
	return err
}
