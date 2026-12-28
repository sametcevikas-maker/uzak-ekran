package node

import (
	"context"
	"errors"
	"slices"
	"strings"
	"testing"
	"time"

	"go.uber.org/zap"

	pb "uzek.local/control-plane/proto"
)

// fakeClock is a registry clock the test moves by hand.
type fakeClock struct{ t time.Time }

func (c *fakeClock) now() time.Time          { return c.t }
func (c *fakeClock) advance(d time.Duration) { c.t = c.t.Add(d) }

func newClockedRegistry() (*Registry, *fakeClock) {
	r := NewRegistry(zap.NewNop().Sugar())
	c := &fakeClock{t: time.Date(2026, 12, 20, 12, 0, 0, 0, time.UTC)}
	r.now = c.now
	return r, c
}

const (
	keyA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
	keyB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB="
)

func req(id, key string) *pb.RegisterNodeRequest {
	return &pb.RegisterNodeRequest{NodeId: id, PublicKey: key, Name: id, Hostname: id + "-host", Tags: []string{"web"}}
}

func TestRegister(t *testing.T) {
	r, clock := newClockedRegistry()
	ctx := context.Background()

	n, err := r.Register(ctx, req("a", keyA))
	if err != nil {
		t.Fatal(err)
	}
	if !n.Online || !n.RegisteredAt.Equal(clock.t) || !n.LastSeen.Equal(clock.t) {
		t.Fatalf("new node %+v", n)
	}

	clock.advance(time.Minute)
	again, err := r.Register(ctx, &pb.RegisterNodeRequest{NodeId: "a", PublicKey: keyA, Hostname: "renamed"})
	if err != nil {
		t.Fatal(err)
	}
	if again != n || n.Hostname != "renamed" || !n.LastSeen.Equal(clock.t) || n.RegisteredAt.Equal(clock.t) {
		t.Fatalf("re-registration did not update the node: %+v", n)
	}

	// Taking over an ID with another key, or a key under another ID, is refused.
	if _, err := r.Register(ctx, req("a", keyB)); !errors.Is(err, ErrNodeIDTaken) {
		t.Fatalf("same id, other key: err = %v", err)
	}
	if got, _ := r.Get("a"); got.PublicKey != keyA {
		t.Fatal("node a was taken over")
	}
	if _, err := r.Register(ctx, req("b", keyA)); !errors.Is(err, ErrPublicKeyTaken) {
		t.Fatalf("same key, other id: err = %v", err)
	}
	if _, ok := r.Get("b"); ok {
		t.Fatal("node b exists after a refused registration")
	}
}

func TestRegisterShortKeyDoesNotPanic(t *testing.T) {
	r, _ := newClockedRegistry()
	if _, err := r.Register(context.Background(), req("short", "abc")); err != nil {
		t.Fatal(err)
	}
	if _, err := r.Register(context.Background(), req("short", "abc")); err != nil {
		t.Fatal(err)
	}
}

func TestRegisterSimple(t *testing.T) {
	r, clock := newClockedRegistry()
	n, err := r.RegisterSimple("a", keyA, "host-1")
	if err != nil || !n.Online || !n.LastSeen.Equal(clock.t) {
		t.Fatalf("new: %+v %v", n, err)
	}
	clock.advance(time.Minute)
	again, err := r.RegisterSimple("a", keyA, "host-2")
	if err != nil || again != n || n.Hostname != "host-2" || !n.LastSeen.Equal(clock.t) {
		t.Fatalf("again: %+v %v", n, err)
	}
	if _, err := r.RegisterSimple("a", keyB, "x"); !errors.Is(err, ErrNodeIDTaken) {
		t.Fatalf("same id, other key: err = %v", err)
	}
	if _, err := r.RegisterSimple("b", keyA, "x"); !errors.Is(err, ErrPublicKeyTaken) {
		t.Fatalf("same key, other id: err = %v", err)
	}
}

func TestHeartbeat(t *testing.T) {
	r, clock := newClockedRegistry()
	if err := r.Heartbeat(context.Background(), "nobody", nil); err == nil {
		t.Fatal("heartbeat for an unknown node accepted")
	}
	n, _ := r.RegisterSimple("a", keyA, "h")
	r.MarkOffline("a")
	clock.advance(30 * time.Second)
	if err := r.Heartbeat(context.Background(), "a", []string{"192.0.2.1:41641"}); err != nil {
		t.Fatal(err)
	}
	if !n.Online || !n.LastSeen.Equal(clock.t) || !slices.Equal(n.Endpoints, []string{"192.0.2.1:41641"}) {
		t.Fatalf("after heartbeat %+v", n)
	}
}

func onlineIDs(r *Registry) []string {
	var ids []string
	for _, n := range r.ListOnline() {
		ids = append(ids, n.ID)
	}
	slices.Sort(ids)
	return ids
}

func TestOnlineAndStaleNodes(t *testing.T) {
	r, clock := newClockedRegistry()
	r.RegisterSimple("old", keyA, "h")
	clock.advance(90 * time.Second)
	r.RegisterSimple("new", keyB, "h")

	if got := onlineIDs(r); !slices.Equal(got, []string{"new", "old"}) {
		t.Fatalf("online %v", got)
	}
	clock.advance(31 * time.Second) // old: 2m01s since last seen
	if got := onlineIDs(r); !slices.Equal(got, []string{"new"}) {
		t.Fatalf("online after 2 min %v", got)
	}
	r.Touch("old")
	if got := onlineIDs(r); !slices.Equal(got, []string{"new", "old"}) {
		t.Fatalf("Touch did not bring the node back: %v", got)
	}
	r.MarkOffline("old")
	if got := onlineIDs(r); !slices.Equal(got, []string{"new"}) {
		t.Fatalf("MarkOffline: %v", got)
	}
	if len(r.List()) != 2 {
		t.Fatal("List must include offline nodes")
	}

	r.Touch("old")
	clock.advance(9 * time.Minute)
	r.Touch("new")
	clock.advance(61 * time.Second) // old: 10m01s, new: 61s
	r.cleanupStaleNodes()
	oldNode, _ := r.Get("old")
	newNode, _ := r.Get("new")
	if oldNode.Online || !newNode.Online {
		t.Fatalf("after cleanup old online=%v new online=%v", oldNode.Online, newNode.Online)
	}
}

func TestSetTags(t *testing.T) {
	r, _ := newClockedRegistry()
	r.RegisterSimple("a", keyA, "h")
	calls := 0
	r.SetOnTags(func(id string) {
		if id != "a" {
			t.Errorf("onTags for %q", id)
		}
		calls++
	})

	if err := r.SetTags("a", []string{"web", "TAG:Web", " db ", "web"}); err != nil {
		t.Fatal(err)
	}
	if tags, _ := r.Tags("a"); !slices.Equal(tags, []string{"web", "db"}) {
		t.Fatalf("tags %v", tags)
	}
	if calls != 1 {
		t.Fatalf("onTags ran %d times", calls)
	}

	many := make([]string, 33)
	for i := range many {
		many[i] = "t" + strings.Repeat("x", i)
	}
	for _, bad := range [][]string{{""}, {strings.Repeat("a", 65)}, {"a b"}, {"ş"}, {"ok", "tag:"}, many} {
		if err := r.SetTags("a", bad); !errors.Is(err, ErrBadTag) {
			t.Errorf("%q: err = %v, want ErrBadTag", bad, err)
		}
	}
	if tags, _ := r.Tags("a"); !slices.Equal(tags, []string{"web", "db"}) {
		t.Fatalf("a rejected call changed the tags: %v", tags)
	}
	if err := r.SetTags("nobody", []string{"web"}); err == nil || errors.Is(err, ErrBadTag) {
		t.Fatalf("unknown node: err = %v", err)
	}
	if calls != 1 {
		t.Fatalf("onTags ran for failed calls (%d)", calls)
	}

	tags, _ := r.Tags("a")
	tags[0] = "changed"
	_, _, metaTags, _ := r.Meta("a")
	metaTags[1] = "changed"
	if tags, _ := r.Tags("a"); !slices.Equal(tags, []string{"web", "db"}) {
		t.Fatalf("Tags/Meta returned the registry's own slice: %v", tags)
	}
}

func TestDelete(t *testing.T) {
	r, _ := newClockedRegistry()
	r.RegisterSimple("a", keyA, "h")
	var deleted []string
	r.SetOnDelete(func(id string) { deleted = append(deleted, id) })

	if err := r.Delete("nobody", "admin@x"); !errors.Is(err, ErrNodeNotFound) {
		t.Fatalf("deleting an unknown node: %v", err)
	}
	if err := r.Delete("a", "admin@x"); err != nil {
		t.Fatal(err)
	}
	if _, ok := r.Get("a"); ok {
		t.Fatal("node still there")
	}
	if _, ok := r.GetByPublicKey(keyA); ok {
		t.Fatal("public key still maps to the deleted node")
	}
	if !slices.Equal(deleted, []string{"a"}) {
		t.Fatalf("onDelete calls %v", deleted)
	}

	// The key stays blocked under any ID; the ID is free for another key.
	for _, id := range []string{"a", "b"} {
		if _, err := r.RegisterSimple(id, keyA, "h"); !errors.Is(err, ErrNodeBlocked) {
			t.Fatalf("deleted node registered as %s: %v", id, err)
		}
	}
	if _, err := r.Register(context.Background(), req("a", keyA)); !errors.Is(err, ErrNodeBlocked) {
		t.Fatalf("deleted node registered over gRPC: %v", err)
	}
	if _, err := r.RegisterSimple("a", keyB, "h"); err != nil {
		t.Fatalf("reinstalled computer under the old ID: %v", err)
	}

	blocked := r.BlockedNodes()
	if len(blocked) != 1 || blocked[0].NodeID != "a" || blocked[0].BlockedBy != "admin@x" || blocked[0].ID != BlockID(keyA) {
		t.Fatalf("blocked nodes %+v", blocked)
	}
	if err := r.Unblock("nobody", "admin@x"); !errors.Is(err, ErrNodeNotFound) {
		t.Fatalf("unblocking an unknown node: %v", err)
	}
	// The ID belongs to keyB now: only the block goes.
	if err := r.Unblock(blocked[0].ID, "admin@x"); err != nil {
		t.Fatal(err)
	}
	if n, ok := r.Get("a"); !ok || n.PublicKey != keyB || len(r.List()) != 1 {
		t.Fatalf("unblocking replaced the reinstalled computer: %+v", r.List())
	}
	if _, err := r.RegisterSimple("b", keyA, "h"); err != nil {
		t.Fatalf("unblocked node: %v", err)
	}
}

func TestUnblockingNeedsRoom(t *testing.T) {
	r, _ := newClockedRegistry()
	r.SetRoom(func(_ string, has int) bool { return has < 1 })
	if _, err := r.RegisterSimple("pc-1", "key-1", "pc-1"); err != nil {
		t.Fatal(err)
	}
	if err := r.Delete("pc-1", "admin@x"); err != nil {
		t.Fatal(err)
	}
	if _, err := r.RegisterSimple("pc-2", "key-2", "pc-2"); err != nil {
		t.Fatal(err)
	}
	if err := r.Unblock(BlockID("key-1"), "admin@x"); !errors.Is(err, ErrTooManyNodes) || !r.Blocked("key-1") {
		t.Fatalf("one computer too many: %v", err)
	}
	if err := r.Delete("pc-2", "admin@x"); err != nil {
		t.Fatal(err)
	}
	if err := r.Unblock(BlockID("key-1"), "admin@x"); err != nil {
		t.Fatalf("with room: %v", err)
	}
}
