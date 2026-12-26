package phones

import (
	"encoding/json"
	"errors"
	"net/netip"
	"os"
	"path/filepath"
	"testing"

	"uzek.local/derp/key"
)

// savedPhone puts a phone's directory into dir as Add leaves it.
func savedPhone(t *testing.T, dir, id, name string) {
	t.Helper()
	b, err := json.Marshal(record{Name: name, PublicKey: key.NewPrivate().Public().String(), Addresses: []netip.Prefix{netip.MustParsePrefix("100.64.0.9/32")}})
	if err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(dir, id), 0o700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, id, "phone.json"), b, 0o600); err != nil {
		t.Fatal(err)
	}
}

// A damaged settings.json (power loss, full disk) or phone does not take the
// other phones down.
func TestDamagedFiles(t *testing.T) {
	dir := t.TempDir()
	savedPhone(t, dir, "aa", "iPad")
	savedPhone(t, dir, "bb", "eski")
	for _, f := range []string{"settings.json", "bb/phone.json"} {
		if err := os.WriteFile(filepath.Join(dir, f), nil, 0o600); err != nil {
			t.Fatal(err)
		}
	}
	m, err := New(Options{Dir: dir})
	if err != nil {
		t.Fatal(err)
	}
	if st := m.Status(); len(st.Phones) != 1 || st.Phones[0].Name != "iPad" {
		t.Errorf("phones %+v", st.Phones)
	}
}

func TestRemoveForgets(t *testing.T) {
	dir := t.TempDir()
	savedPhone(t, dir, "aa", "iPad")
	savedPhone(t, dir, "bb", "iPhone")
	m, err := New(Options{Dir: dir})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := m.Remove("ipad"); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(filepath.Join(dir, "aa")); !errors.Is(err, os.ErrNotExist) {
		t.Errorf("files left: %v", err)
	}

	// Not deletable: the caller must hear that the phone can come back.
	stuck := filepath.Join(dir, "bb")
	if err := os.Chmod(stuck, 0o500); err != nil {
		t.Fatal(err)
	}
	defer os.Chmod(stuck, 0o700)
	if f, err := os.Create(filepath.Join(stuck, "x")); err == nil {
		f.Close()
		t.Skip("this user can write to a read-only directory")
	}
	if _, err := m.Remove("iPhone"); !errors.Is(err, ErrNotForgotten) {
		t.Errorf("got %v, want ErrNotForgotten", err)
	}
	if n := len(m.Status().Phones); n != 0 {
		t.Errorf("%d phones still there", n)
	}
}
