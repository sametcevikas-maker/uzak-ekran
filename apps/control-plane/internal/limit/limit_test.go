package limit

import (
	"sync"
	"sync/atomic"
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
	l.Undo("a")
	if !l.Take("a") || l.Take("a") {
		t.Error("what was taken back makes room for one")
	}
	l.Undo("nobody")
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

func TestTakeAtOnce(t *testing.T) {
	l := New(5, time.Minute)
	var taken atomic.Int32
	var wg sync.WaitGroup
	for range 100 {
		wg.Go(func() {
			if l.Take("a") {
				taken.Add(1)
			}
		})
	}
	wg.Wait()
	if taken.Load() != 5 {
		t.Errorf("%d of 100 at once were taken, want 5", taken.Load())
	}
}
