// Package limit counts things that may happen only so often.
package limit

import (
	"sync"
	"time"
)

// Limiter allows max events per key in a sliding window.
type Limiter struct {
	mu     sync.Mutex
	events map[string][]time.Time
	max    int
	window time.Duration
	sweep  time.Time // when the keys nobody asks about were last dropped
}

// New makes a Limiter.
func New(max int, window time.Duration) *Limiter {
	return &Limiter{events: map[string][]time.Time{}, max: max, window: window, sweep: time.Now()}
}

func (l *Limiter) recent(key string, now time.Time) []time.Time {
	kept := l.events[key][:0]
	for _, t := range l.events[key] {
		if now.Sub(t) < l.window {
			kept = append(kept, t)
		}
	}
	if len(kept) == 0 {
		delete(l.events, key)
		return nil
	}
	l.events[key] = kept
	return kept
}

// Blocked reports whether key has used up its events.
func (l *Limiter) Blocked(key string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	return len(l.recent(key, time.Now())) >= l.max
}

// Add counts one event.
func (l *Limiter) Add(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	l.add(key, time.Now())
}

// add is Add for who holds l.mu.
func (l *Limiter) add(key string, now time.Time) {
	if now.Sub(l.sweep) > l.window {
		l.sweep = now
		for k := range l.events {
			l.recent(k, now)
		}
	}
	l.events[key] = append(l.recent(key, now), now)
}

// Take is Add unless key is Blocked; it reports whether there was room. Many
// at once get no more than the limit.
func (l *Limiter) Take(key string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()
	now := time.Now()
	if len(l.recent(key, now)) >= l.max {
		return false
	}
	l.add(key, now)
	return true
}

// Undo takes back key's last event.
func (l *Limiter) Undo(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	if n := len(l.events[key]); n > 1 {
		l.events[key] = l.events[key][:n-1]
	} else {
		delete(l.events, key)
	}
}

// Reset forgets key's events.
func (l *Limiter) Reset(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	delete(l.events, key)
}
