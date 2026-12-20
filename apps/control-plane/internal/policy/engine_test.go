package policy

import (
	"errors"
	"reflect"
	"sync"
	"testing"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/config"
)

func samplePolicy() *Policy {
	return &Policy{
		Rules: []config.ACLRule{{
			Action: "accept", Src: []string{"tag:ops"}, Dst: []string{"tag:web:*"},
			Ports: []string{"443"}, Protocol: "tcp",
		}},
		TagOwners:     map[string]string{"tag:ops": "admin@example.com"},
		SubnetRouters: []string{"router-1"},
		ExitNodes:     []string{"exit-1"},
	}
}

func newPlainEngine(t *testing.T) *Engine {
	t.Helper()
	e := NewEngine(config.PolicyConfig{}, zap.NewNop().Sugar())
	if err := e.UpdatePolicy(samplePolicy()); err != nil {
		t.Fatal(err)
	}
	return e
}

// What GetPolicy hands out is the caller's to change: it must not reach the
// engine, whose rules decide which mesh nodes may talk.
func TestGetPolicyReturnsCopies(t *testing.T) {
	e := newPlainEngine(t)
	p := e.GetPolicy()
	p.Rules[0].Action = "deny"
	p.Rules[0].Src[0] = "*"
	p.Rules[0].Dst[0] = "*:*"
	p.Rules[0].Ports[0] = "1-65535"
	p.TagOwners["tag:ops"] = "attacker@example.com"
	p.TagOwners["tag:new"] = "x"
	p.SubnetRouters[0] = "x"
	p.ExitNodes[0] = "x"

	if got := e.GetPolicy(); !reflect.DeepEqual(got, samplePolicy()) {
		t.Fatalf("changing GetPolicy's result changed the engine:\n got %+v\nwant %+v", got, samplePolicy())
	}
	r := e.Rules()
	r[0].Src[0] = "*"
	if got := e.Rules(); got[0].Src[0] != "tag:ops" {
		t.Fatalf("changing Rules' result changed the engine: %v", got)
	}
}

func TestUpdatePolicyKeepsACopy(t *testing.T) {
	e := NewEngine(config.PolicyConfig{}, zap.NewNop().Sugar())
	in := samplePolicy()
	if err := e.UpdatePolicy(in); err != nil {
		t.Fatal(err)
	}
	in.Rules[0].Src[0] = "*"
	in.TagOwners["tag:ops"] = "attacker@example.com"
	in.SubnetRouters[0] = "x"
	if got := e.GetPolicy(); !reflect.DeepEqual(got, samplePolicy()) {
		t.Fatalf("changing the policy passed to UpdatePolicy changed the engine:\n got %+v", got)
	}
}

func TestRejectedPolicyChangesNothing(t *testing.T) {
	e := newPlainEngine(t)
	calls := 0
	e.SetOnChange(func() { calls++ })
	e.SetValidator(func([]config.ACLRule) error { return errors.New("no") })

	err := e.UpdatePolicy(&Policy{Rules: rule("*")})
	if !errors.Is(err, ErrInvalidPolicy) {
		t.Fatalf("err = %v, want ErrInvalidPolicy", err)
	}
	if calls != 0 {
		t.Fatalf("onChange ran %d times for a rejected policy", calls)
	}
	if got := e.GetPolicy(); !reflect.DeepEqual(got, samplePolicy()) {
		t.Fatalf("rejected policy was applied: %+v", got)
	}
}

func TestOnChangeSeesTheNewPolicyOnce(t *testing.T) {
	e := newPlainEngine(t)
	var seen [][]config.ACLRule
	e.SetOnChange(func() { seen = append(seen, e.Rules()) })
	if err := e.UpdatePolicy(&Policy{Rules: rule("tag:new")}); err != nil {
		t.Fatal(err)
	}
	if len(seen) != 1 || seen[0][0].Src[0] != "tag:new" {
		t.Fatalf("onChange calls and rules seen: %v", seen)
	}
}

func TestConcurrentUse(t *testing.T) {
	e := newPlainEngine(t)
	e.SetOnChange(func() { _ = e.GetPolicy() })
	var wg sync.WaitGroup
	for g := 0; g < 8; g++ {
		wg.Add(1)
		go func(g int) {
			defer wg.Done()
			for i := 0; i < 200; i++ {
				switch (g + i) % 3 {
				case 0:
					p := e.GetPolicy()
					p.TagOwners["k"] = "v" // must touch only the copy
				case 1:
					_ = e.UpdatePolicy(samplePolicy())
				default:
					_ = e.Rules()
				}
			}
		}(g)
	}
	wg.Wait()
}
