package limit

import (
	"testing"
	"time"
)

func TestLimiter(t *testing.T) {
	l := New(2, 50*time.Millisecond)
	if !l.Take("a") || !l.Take("a") || l.Take("a") || !l.Blocked("a") {
		t.Error("two events are allowed, not three")
	}
	if !l.Take("b") {
		t.Error("another key has its own events")
	}
	l.Reset("a")
	if l.Blocked("a") {
		t.Error("blocked after a reset")
	}
	time.Sleep(60 * time.Millisecond)
	l.Add("c")
	if len(l.events) != 1 {
		t.Errorf("old keys are kept: %v", l.events)
	}
}
