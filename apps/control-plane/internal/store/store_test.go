package store

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
	"time"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/policy"
)

func openTemp(t *testing.T) (*DB, string) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "data", "uzek.db") // the directory does not exist yet
	db, err := Open(path)
	if err != nil {
		t.Fatalf("Open: %v", err)
	}
	t.Cleanup(func() { db.Close() })
	return db, path
}

func sampleNode(id, key string) node.Node {
	return node.Node{
		ID: id, PublicKey: key, Name: "PC " + id, Hostname: id + ".lan", OS: "windows", Arch: "amd64", Version: "1.0.0",
		Endpoints: []string{"192.0.2.1:41641"}, DERPRegion: "r1", Tags: []string{"office", "dev"},
		Capabilities: []string{"video"}, Metadata: map[string]string{"k": "v"},
		RegisteredAt: time.UnixMilli(1_700_000_000_000), LastSeen: time.UnixMilli(1_700_000_100_000),
	}
}

func TestOpenCreatesSchemaAndIsIdempotent(t *testing.T) {
	db, path := openTemp(t)
	if v, err := db.SchemaVersion(); err != nil || v != len(migrations) {
		t.Fatalf("schema version = %d, %v; want %d", v, err, len(migrations))
	}
	for _, f := range []string{path, path + "-wal", path + "-shm"} {
		if info, err := os.Stat(f); err != nil || info.Mode().Perm()&0o077 != 0 {
			t.Fatalf("mode of %s: %v %v (want owner only)", f, info, err)
		}
	}
	if err := db.Close(); err != nil {
		t.Fatal(err)
	}
	db2, err := Open(path) // opening again must not re-run the migrations
	if err != nil {
		t.Fatalf("reopen: %v", err)
	}
	defer db2.Close()
	if v, _ := db2.SchemaVersion(); v != len(migrations) {
		t.Fatalf("schema version after reopen = %d", v)
	}
}

func TestOpenRefusesANewerSchema(t *testing.T) {
	db, path := openTemp(t)
	if _, err := db.db.Exec("PRAGMA user_version = 99"); err != nil {
		t.Fatal(err)
	}
	db.Close()
	if _, err := Open(path); !errors.Is(err, ErrNewerSchema) {
		t.Fatalf("Open of a newer schema: %v, want ErrNewerSchema", err)
	}
}

func TestNodesRoundTrip(t *testing.T) {
	db, _ := openTemp(t)
	a, b := sampleNode("pc-a", "KEY-A"), sampleNode("pc-b", "KEY-B")
	for _, n := range []node.Node{a, b} {
		if err := db.SaveNode(n); err != nil {
			t.Fatal(err)
		}
	}
	got, err := db.LoadNodes()
	if err != nil || len(got) != 2 {
		t.Fatalf("LoadNodes = %d nodes, %v", len(got), err)
	}
	n := got[0]
	if n.ID != "pc-a" || n.PublicKey != "KEY-A" || n.Name != a.Name || n.Hostname != a.Hostname || n.OS != "windows" ||
		n.DERPRegion != "r1" || len(n.Tags) != 2 || n.Tags[0] != "office" || n.Metadata["k"] != "v" ||
		len(n.Endpoints) != 1 || len(n.Capabilities) != 1 {
		t.Fatalf("node did not round-trip: %+v", n)
	}
	if !n.RegisteredAt.Equal(a.RegisteredAt) || !n.LastSeen.Equal(a.LastSeen) {
		t.Fatalf("times: %v %v", n.RegisteredAt, n.LastSeen)
	}

	// Saving again updates the row; registered_at stays the first one.
	a.Tags = []string{"only"}
	a.RegisteredAt = time.UnixMilli(5)
	if err := db.SaveNode(a); err != nil {
		t.Fatal(err)
	}
	got, _ = db.LoadNodes()
	if len(got) != 2 || len(got[0].Tags) != 1 || got[0].Tags[0] != "only" || !got[0].RegisteredAt.Equal(time.UnixMilli(1_700_000_000_000)) {
		t.Fatalf("update: %+v", got[0])
	}

	if err := db.SaveLastSeen(map[string]time.Time{"pc-b": time.UnixMilli(1_800_000_000_000), "gone": time.UnixMilli(1)}); err != nil {
		t.Fatal(err)
	}
	got, _ = db.LoadNodes()
	if !got[1].LastSeen.Equal(time.UnixMilli(1_800_000_000_000)) {
		t.Fatalf("last seen = %v", got[1].LastSeen)
	}

	if err := db.BlockNode(node.BlockedNode{NodeID: "pc-a", PublicKey: "KEY-A"}); err != nil {
		t.Fatal(err)
	}
	if got, _ = db.LoadNodes(); len(got) != 1 || got[0].ID != "pc-b" {
		t.Fatalf("after delete: %+v", got)
	}
}

func TestPublicKeyIsUnique(t *testing.T) {
	db, _ := openTemp(t)
	if err := db.SaveNode(sampleNode("pc-a", "SAME")); err != nil {
		t.Fatal(err)
	}
	if err := db.SaveNode(sampleNode("pc-b", "SAME")); err == nil {
		t.Fatal("two node IDs with one public key were accepted")
	}
}

func TestSettings(t *testing.T) {
	db, _ := openTemp(t)
	if _, found, err := db.GetSetting("x"); found || err != nil {
		t.Fatalf("missing setting: %v %v", found, err)
	}
	if err := db.SetSetting("x", "1"); err != nil {
		t.Fatal(err)
	}
	if err := db.SetSetting("x", "2"); err != nil {
		t.Fatal(err)
	}
	if v, found, err := db.GetSetting("x"); v != "2" || !found || err != nil {
		t.Fatalf("setting = %q %v %v", v, found, err)
	}
	if err := db.DeleteSetting("x"); err != nil {
		t.Fatal(err)
	}
	if _, found, _ := db.GetSetting("x"); found {
		t.Fatal("setting still there after delete")
	}
}

// restart builds what main builds: a registry and a policy engine on the
// database at path.
func restart(t *testing.T, path string) (*node.Registry, *policy.Engine, *DB) {
	t.Helper()
	db, err := Open(path)
	if err != nil {
		t.Fatalf("Open: %v", err)
	}
	log := zap.NewNop().Sugar()
	reg := node.NewRegistry(log)
	reg.SetPersister(db)
	if _, err := reg.Load(); err != nil {
		t.Fatalf("Load: %v", err)
	}
	eng := policy.NewEngine(config.PolicyConfig{DefaultACL: []config.ACLRule{{Action: "accept", Src: []string{"*"}, Dst: []string{"*:*"}}}}, log)
	eng.SetSettings(db)
	return reg, eng, db
}

// What the database is for: a restart keeps who is enrolled and under which
// key, the tags set in the panel, and the policy saved there.
func TestRegistryAndPolicySurviveARestart(t *testing.T) {
	path := filepath.Join(t.TempDir(), "uzek.db")
	reg, eng, db := restart(t, path)

	if _, err := reg.RegisterSimple("pc-1", "KEY-1", "pc-1.lan"); err != nil {
		t.Fatal(err)
	}
	if err := reg.SetTags("pc-1", []string{"tag:Office", "dev"}); err != nil {
		t.Fatal(err)
	}
	reg.Touch("pc-1")
	if err := reg.FlushLastSeen(); err != nil {
		t.Fatal(err)
	}
	newPolicy := &policy.Policy{
		Rules:     []config.ACLRule{{Action: "accept", Src: []string{"tag:office"}, Dst: []string{"tag:dev:22"}}},
		TagOwners: map[string]string{"office": "admin"},
	}
	if err := eng.UpdatePolicy(newPolicy); err != nil {
		t.Fatal(err)
	}
	db.Close()

	reg2, eng2, db2 := restart(t, path)
	defer db2.Close()

	n, ok := reg2.Get("pc-1")
	if !ok {
		t.Fatal("node is gone after a restart")
	}
	if n.Online {
		t.Error("a node loaded from the database must start offline")
	}
	if n.Hostname != "pc-1.lan" || len(n.Tags) != 2 || n.Tags[0] != "office" || n.Tags[1] != "dev" {
		t.Errorf("node after restart: %+v", n)
	}
	if time.Since(n.LastSeen) > time.Minute {
		t.Errorf("last_seen was not saved: %v", n.LastSeen)
	}

	// The key stays bound to the ID: another key cannot take the ID over,
	// and the same key can enroll again.
	if _, err := reg2.RegisterSimple("pc-1", "OTHER-KEY", "evil"); !errors.Is(err, node.ErrNodeIDTaken) {
		t.Errorf("another key for a known ID after a restart: %v, want ErrNodeIDTaken", err)
	}
	if _, err := reg2.RegisterSimple("pc-1", "KEY-1", "pc-1.lan"); err != nil {
		t.Errorf("same key again: %v", err)
	}
	if _, err := reg2.RegisterSimple("pc-2", "KEY-1", "x"); !errors.Is(err, node.ErrPublicKeyTaken) {
		t.Errorf("a known key under a new ID: %v, want ErrPublicKeyTaken", err)
	}

	if saved, err := eng2.LoadSaved(); err != nil || !saved {
		t.Fatalf("LoadSaved = %v, %v", saved, err)
	}
	got := eng2.GetPolicy()
	if len(got.Rules) != 1 || got.Rules[0].Src[0] != "tag:office" || got.TagOwners["office"] != "admin" {
		t.Errorf("policy after restart: %+v", got)
	}

	// Deleting removes the row for good.
	if err := reg2.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	db2.Close()
	reg3, _, db3 := restart(t, path)
	defer db3.Close()
	if _, ok := reg3.Get("pc-1"); ok {
		t.Error("a deleted node came back after a restart")
	}
}
