package meetings

import (
	"context"
	"time"

	"uzek.local/control-plane/internal/recorder"
)

// For meetings_test, which cannot be in this package: the store it uses imports it.

// Running is a recording under way.
type Running = running

func (s *Service) SetRecorder(record func(context.Context, recorder.Options) (Running, error)) {
	s.archive.record = record
}

func (s *Service) SetFreeSpace(free uint64) {
	s.archive.free = func(string) (uint64, error) { return free, nil }
}

func (s *Service) SetNow(now func() time.Time) { s.now = now }

func (s *Service) SetQuotaFull(full func(user string) bool) { s.opts.QuotaFull = full }
