package config

import (
	"os"
	"path/filepath"
	"runtime"
	"testing"

	"uzek.local/derp/key"
)

func TestInlineKeysWriteNoFiles(t *testing.T) {
	dir := t.TempDir()
	n, d := key.NewPrivate(), key.NewPrivate()
	c := &Config{StateDir: dir, PrivateKey: n.String(), DiscoKey: d.String()}
	gotN, gotD, err := c.Keys()
	if err != nil {
		t.Fatal(err)
	}
	if gotN != n || gotD != d {
		t.Fatal("inline keys not used")
	}
	if entries, _ := os.ReadDir(dir); len(entries) != 0 {
		t.Fatalf("state dir got %d files for inline keys", len(entries))
	}
}

func TestKeysNeedAPlace(t *testing.T) {
	if _, _, err := (&Config{}).Keys(); err == nil {
		t.Fatal("no inline key and no state_dir accepted")
	}
	if _, _, err := (&Config{PrivateKey: "not a key"}).Keys(); err == nil {
		t.Fatal("bad inline key accepted")
	}
}

func TestKeysAreGeneratedOnceAndKept(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "state")
	c := &Config{StateDir: dir}
	n1, d1, err := c.Keys()
	if err != nil {
		t.Fatal(err)
	}
	if n1.IsZero() || d1.IsZero() || n1 == d1 {
		t.Fatal("generated keys are zero or equal")
	}
	n2, d2, err := c.Keys()
	if err != nil {
		t.Fatal(err)
	}
	if n1 != n2 || d1 != d2 {
		t.Fatal("second call returned different keys: a restart would change the node's identity")
	}
	for _, name := range []string{"node.key", "disco.key"} {
		checkKeyFile(t, filepath.Join(dir, name))
	}
}

// A damaged key file must stop meshd: quietly making a new key would give
// the node a new identity that the control plane does not know.
func TestCorruptKeyFileIsAnError(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "node.key")
	if err := os.WriteFile(path, []byte("garbage\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, _, err := (&Config{StateDir: dir}).Keys(); err == nil {
		t.Fatal("corrupt node.key accepted")
	}
	if b, _ := os.ReadFile(path); string(b) != "garbage\n" {
		t.Fatal("corrupt node.key was overwritten")
	}
}

func TestSavedKeysAreLoaded(t *testing.T) {
	dir := t.TempDir()
	c := &Config{StateDir: dir}
	if _, _, err := c.Keys(); err != nil {
		t.Fatal(err)
	}
	n, d := key.NewPrivate(), key.NewPrivate()
	if err := c.SaveNodeKey(n); err != nil {
		t.Fatal(err)
	}
	if err := c.SaveDiscoKey(d); err != nil {
		t.Fatal(err)
	}
	gotN, gotD, err := c.Keys()
	if err != nil {
		t.Fatal(err)
	}
	if gotN != n || gotD != d {
		t.Fatal("Keys did not return the saved keys")
	}
	entries, _ := os.ReadDir(dir)
	for _, e := range entries {
		if filepath.Ext(e.Name()) == ".new" {
			t.Fatalf("temporary file %s left behind", e.Name())
		}
	}
	checkKeyFile(t, filepath.Join(dir, "node.key"))
}

func TestPrepareStateDirEmptyAndNested(t *testing.T) {
	if err := (&Config{}).PrepareStateDir(); err != nil {
		t.Fatalf("empty state_dir: %v", err)
	}
	dir := filepath.Join(t.TempDir(), "a", "state")
	if err := (&Config{StateDir: dir}).PrepareStateDir(); err != nil {
		t.Fatal(err)
	}
	fi, err := os.Stat(dir)
	if err != nil || !fi.IsDir() {
		t.Fatalf("state dir not created: %v", err)
	}
	if runtime.GOOS != "windows" && fi.Mode().Perm() != 0o700 {
		t.Fatalf("state dir mode %v, want 0700", fi.Mode().Perm())
	}
}

func checkKeyFile(t *testing.T, path string) {
	t.Helper()
	fi, err := os.Stat(path)
	if err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS != "windows" && fi.Mode().Perm() != 0o600 {
		t.Fatalf("%s mode %v, want 0600", filepath.Base(path), fi.Mode().Perm())
	}
}
