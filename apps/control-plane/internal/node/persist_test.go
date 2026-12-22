package node

import (
	"context"
	"errors"
	"sync"
	"testing"
	"time"

	"go.uber.org/zap"
)

// fakeStore keeps nodes in memory. The enrollment key methods come from the
// nil Persister: they are tested on the real database (internal/store).
type fakeStore struct {
	Persister
	mu       sync.Mutex
	nodes    map[string]Node
	seen     map[string]time.Time
	failSave bool
	failSeen bool
	blocked  map[string]BlockedNode
}

func newFakeStore() *fakeStore {
	return &fakeStore{nodes: map[string]Node{}, seen: map[string]time.Time{}, blocked: map[string]BlockedNode{}}
}

func (f *fakeStore) LoadNodes() ([]*Node, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	var out []*Node
	for _, n := range f.nodes {
		n := n
		out = append(out, &n)
	}
	return out, nil
}

func (f *fakeStore) SaveNode(n Node) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failSave {
		return errors.New("disk full")
	}
	f.nodes[n.ID] = n
	return nil
}

func (f *fakeStore) BlockNode(b BlockedNode) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failSave {
		return errors.New("disk full")
	}
	delete(f.nodes, b.NodeID)
	f.blocked[b.PublicKey] = b
	return nil
}

func (f *fakeStore) UnblockNode(publicKey string, restored *Node) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failSave {
		return errors.New("disk full")
	}
	delete(f.blocked, publicKey)
	if restored != nil {
		f.nodes[restored.ID] = *restored
	}
	return nil
}

func (f *fakeStore) LoadBlockedNodes() ([]BlockedNode, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	var out []BlockedNode
	for _, b := range f.blocked {
		out = append(out, b)
	}
	return out, nil
}

func (f *fakeStore) SaveLastSeen(m map[string]time.Time) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.failSeen {
		return errors.New("disk full")
	}
	for id, t := range m {
		f.seen[id] = t
	}
	return nil
}

func persistRegistry(f *fakeStore) *Registry {
	r := NewRegistry(zap.NewNop().Sugar())
	r.SetPersister(f)
	return r
}

func TestRegistryWritesThrough(t *testing.T) {
	f := newFakeStore()
	r := persistRegistry(f)

	if _, err := r.RegisterSimple("pc-1", "KEY-1", "host-1"); err != nil {
		t.Fatal(err)
	}
	if got, ok := f.nodes["pc-1"]; !ok || got.PublicKey != "KEY-1" || got.Hostname != "host-1" {
		t.Fatalf("registration not saved: %+v", f.nodes)
	}

	if _, err := r.RegisterSimple("pc-1", "KEY-1", "renamed"); err != nil {
		t.Fatal(err)
	}
	if f.nodes["pc-1"].Hostname != "renamed" {
		t.Errorf("re-registration not saved: %+v", f.nodes["pc-1"])
	}

	if err := r.SetTags("pc-1", []string{"office"}); err != nil {
		t.Fatal(err)
	}
	if got := f.nodes["pc-1"].Tags; len(got) != 1 || got[0] != "office" {
		t.Errorf("tags not saved: %v", got)
	}

	// A block that cannot be saved must not look done.
	f.failSave = true
	if err := r.Delete("pc-1", "admin@x"); err == nil {
		t.Fatal("delete reported success although the store failed")
	}
	if _, ok := r.Get("pc-1"); !ok || r.Blocked("KEY-1") {
		t.Fatal("failed delete changed the registry")
	}
	f.failSave = false
	if err := r.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	if _, ok := f.nodes["pc-1"]; ok || f.blocked["KEY-1"].NodeID != "pc-1" || f.blocked["KEY-1"].BlockedBy != "admin@x" {
		t.Errorf("delete not saved: %+v %+v", f.nodes, f.blocked)
	}

	// The block is still there after a restart.
	r2 := persistRegistry(f)
	if _, err := r2.Load(); err != nil {
		t.Fatal(err)
	}
	if _, err := r2.RegisterSimple("pc-1", "KEY-1", "host-1"); !errors.Is(err, ErrNodeBlocked) {
		t.Errorf("blocked node registered after a restart: %v", err)
	}
}

func TestLoadStartsNodesOfflineAndKeepsTheirKeys(t *testing.T) {
	f := newFakeStore()
	f.nodes["pc-1"] = Node{ID: "pc-1", PublicKey: "KEY-1", Online: true, Tags: []string{"x"}}
	f.nodes["junk"] = Node{ID: "junk"} // no public key: not a usable row
	r := persistRegistry(f)

	n, err := r.Load()
	if err != nil || n != 1 {
		t.Fatalf("Load = %d, %v", n, err)
	}
	got, ok := r.Get("pc-1")
	if !ok || got.Online {
		t.Fatalf("loaded node: %+v %v", got, ok)
	}
	if got.Endpoints == nil || got.Capabilities == nil || got.Metadata == nil {
		t.Errorf("nil collections would break JSON output: %+v", got)
	}
	if k, ok := r.GetByPublicKey("KEY-1"); !ok || k.ID != "pc-1" {
		t.Error("public key index not rebuilt")
	}
	if _, err := r.RegisterSimple("pc-1", "OTHER", "h"); !errors.Is(err, ErrNodeIDTaken) {
		t.Errorf("known ID with another key: %v", err)
	}
	r.Touch("pc-1")
	if got, _ := r.Get("pc-1"); !got.Online {
		t.Error("Touch must bring a loaded node online")
	}
}

func TestLastSeenIsBatched(t *testing.T) {
	f := newFakeStore()
	r := persistRegistry(f)
	if _, err := r.RegisterSimple("pc-1", "KEY-1", "h"); err != nil {
		t.Fatal(err)
	}
	if _, err := r.RegisterSimple("pc-2", "KEY-2", "h"); err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 100; i++ {
		r.Touch("pc-1")
	}
	if len(f.seen) != 0 {
		t.Fatal("last_seen written before a flush")
	}
	if err := r.FlushLastSeen(); err != nil {
		t.Fatal(err)
	}
	if len(f.seen) != 1 || f.seen["pc-1"].IsZero() {
		t.Fatalf("only the touched node is flushed: %v", f.seen)
	}
	f.seen = map[string]time.Time{}
	if err := r.FlushLastSeen(); err != nil || len(f.seen) != 0 {
		t.Fatalf("nothing changed, nothing written: %v %v", f.seen, err)
	}
}

func TestFlushFailureIsRetried(t *testing.T) {
	f := newFakeStore()
	r := persistRegistry(f)
	if _, err := r.RegisterSimple("pc-1", "KEY-1", "h"); err != nil {
		t.Fatal(err)
	}
	r.Touch("pc-1")
	f.failSeen = true
	if err := r.FlushLastSeen(); err == nil {
		t.Fatal("expected the store error")
	}
	f.failSeen = false
	if err := r.FlushLastSeen(); err != nil || f.seen["pc-1"].IsZero() {
		t.Fatalf("second flush: %v %v", err, f.seen)
	}
}

func TestStoreFailureDoesNotLoseTheRegistration(t *testing.T) {
	f := newFakeStore()
	f.failSave = true
	r := persistRegistry(f)
	if _, err := r.RegisterSimple("pc-1", "KEY-1", "h"); err != nil {
		t.Fatalf("a full disk must not refuse an agent: %v", err)
	}
	if _, ok := r.Get("pc-1"); !ok {
		t.Fatal("registration lost")
	}
}

func TestRunPersistenceFlushesOnStop(t *testing.T) {
	f := newFakeStore()
	r := persistRegistry(f)
	if _, err := r.RegisterSimple("pc-1", "KEY-1", "h"); err != nil {
		t.Fatal(err)
	}
	r.Touch("pc-1")
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan struct{})
	go func() { r.RunPersistence(ctx, time.Hour); close(done) }()
	cancel()
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		t.Fatal("RunPersistence did not stop")
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.seen["pc-1"].IsZero() {
		t.Fatal("last_seen not flushed at stop")
	}
}

func TestNoStoreMeansMemoryOnly(t *testing.T) {
	r := NewRegistry(zap.NewNop().Sugar())
	if n, err := r.Load(); n != 0 || err != nil {
		t.Fatalf("Load without a store: %d %v", n, err)
	}
	if _, err := r.RegisterSimple("pc-1", "KEY-1", "h"); err != nil {
		t.Fatal(err)
	}
	r.Touch("pc-1")
	if err := r.FlushLastSeen(); err != nil {
		t.Fatal(err)
	}
}
