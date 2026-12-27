package node

import (
	"errors"
	"testing"

	"go.uber.org/zap"
)

func TestUpdateMetadata(t *testing.T) {
	r := NewRegistry(zap.NewNop().Sugar())
	n, err := r.RegisterSimple("pc", "key", "host")
	if err != nil {
		t.Fatal(err)
	}
	before := n.Metadata
	if err := r.UpdateMetadata("pc", map[string]string{"a": "1", "b": "2"}); err != nil {
		t.Fatal(err)
	}
	if err := r.UpdateMetadata("pc", map[string]string{"a": "", "c": "3"}); err != nil {
		t.Fatal(err)
	}
	got, ok := r.Metadata("pc")
	if !ok || len(got) != 2 || got["b"] != "2" || got["c"] != "3" {
		t.Errorf("metadata %v, %v", got, ok)
	}
	if len(before) != 0 {
		t.Error("a map that was handed out changed")
	}
	got["b"] = "x"
	if again, _ := r.Metadata("pc"); again["b"] != "2" {
		t.Error("Metadata returned the registry's own map")
	}
	if err := r.UpdateMetadata("other", nil); !errors.Is(err, ErrNodeNotFound) {
		t.Errorf("unknown node: %v", err)
	}
	if _, ok := r.Metadata("other"); ok {
		t.Error("metadata of an unknown node")
	}
}

func TestSetOS(t *testing.T) {
	r := NewRegistry(zap.NewNop().Sugar())
	if _, err := r.RegisterSimple("phone", "key", "iPhone"); err != nil {
		t.Fatal(err)
	}
	r.SetOS("phone", "")
	if n, _ := r.Get("phone"); n.OS != "windows" {
		t.Errorf("an empty report changed the OS to %q", n.OS)
	}
	r.SetOS("phone", "telefon")
	// Enrolling again (a restarted gateway) keeps it.
	if _, err := r.RegisterSimple("phone", "key", "iPhone"); err != nil {
		t.Fatal(err)
	}
	if n, _ := r.Get("phone"); n.OS != "telefon" {
		t.Errorf("OS = %q", n.OS)
	}
	r.SetOS("other", "linux") // unknown: ignored
}
