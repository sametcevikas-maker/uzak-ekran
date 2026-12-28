package chat

import (
	"context"
	"time"
)

// For chat_test, which cannot be in this package: the store it uses imports it.

func (s *Service) SetNow(now func() time.Time) { s.now = now }
func (s *Service) CheckCalls()                 { s.checkCalls(context.Background()) }
func (s *Service) DropUnsent()                 { s.dropUnsent() }

func SetAwayAfter(d time.Duration) { awayAfter = d }

// SetPushTimes makes notifications go by these instead of seconds.
func SetPushTimes(reading, check, every time.Duration) {
	readingTime, ringCheck, ringEvery = reading, check, every
}
