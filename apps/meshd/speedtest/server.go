package speedtest

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"net"
	"net/netip"
	"sync"
	"time"
)

// testTimeout frees the server for another client after a silent one.
const testTimeout = 3 * time.Second

// Server answers speed tests, one client at a time.
type Server struct {
	// Allowed tells whether a source address belongs to a mesh peer.
	Allowed func(netip.Addr) bool

	secret [32]byte
	pc     net.PacketConn

	mu   sync.Mutex
	test *test
}

type test struct {
	id     uint64
	from   netip.AddrPort
	seen   time.Time
	run    uint32
	dir    byte
	recv   counter // dirUp
	sent   uint32  // dirDown, once done
	done   bool    // dirDown: sending is over
	cancel chan struct{}
}

// Serve answers tests on pc until it is closed.
func (s *Server) Serve(pc net.PacketConn) error {
	if _, err := rand.Read(s.secret[:]); err != nil {
		return err
	}
	s.pc = pc
	defer func() {
		s.mu.Lock()
		s.endLocked()
		s.mu.Unlock()
	}()
	buf := make([]byte, 2048)
	for {
		n, addr, err := pc.ReadFrom(buf)
		if err != nil {
			return err
		}
		ua, ok := addr.(*net.UDPAddr)
		if !ok {
			continue
		}
		from := ua.AddrPort()
		from = netip.AddrPortFrom(from.Addr().Unmap(), from.Port())
		if s.Allowed != nil && !s.Allowed(from.Addr()) {
			continue
		}
		s.handle(buf[:n], from, time.Now())
	}
}

func (s *Server) endLocked() {
	if s.test != nil {
		close(s.test.cancel)
		s.test = nil
	}
}

func (s *Server) cookie(from netip.AddrPort, id uint64) []byte {
	m := hmac.New(sha256.New, s.secret[:])
	a, _ := from.MarshalBinary()
	m.Write(a)
	m.Write(binary.BigEndian.AppendUint64(nil, id))
	return m.Sum(nil)[:cookieLen]
}

func (s *Server) reply(to netip.AddrPort, b []byte) error {
	_, err := s.pc.WriteTo(b, net.UDPAddrFromAddrPort(to))
	return err
}

func (s *Server) handle(b []byte, from netip.AddrPort, now time.Time) {
	t, id, body, ok := decode(b)
	if !ok {
		return
	}
	switch t {
	case msgHello:
		if len(b) >= helloLen {
			s.reply(from, encode(msgWelcome, id, s.cookie(from, id)))
		}
		return
	case msgData:
		s.mu.Lock()
		if ts := s.test; ts != nil && ts.id == id && ts.from == from && ts.dir == dirUp &&
			len(body) >= 4 && binary.BigEndian.Uint32(body) == ts.run {
			ts.recv.add(len(b), now)
			ts.seen = now
		}
		s.mu.Unlock()
		return
	}
	// Everything else must prove that the client receives at its address.
	if len(body) < cookieLen || !hmac.Equal(body[:cookieLen], s.cookie(from, id)) {
		return
	}
	body = body[cookieLen:]
	switch t {
	case msgEcho:
		if len(body) == 8 {
			s.reply(from, encode(msgEchoed, id, body))
		}
	case msgStart:
		if len(body) == 4+1+8+4 {
			s.start(id, from, now, body)
		}
	case msgEnd:
		if len(body) == 4 {
			s.report(id, from, now, binary.BigEndian.Uint32(body))
		}
	case msgBye:
		s.mu.Lock()
		if s.test != nil && s.test.id == id && s.test.from == from {
			s.endLocked()
		}
		s.mu.Unlock()
	}
}

func (s *Server) start(id uint64, from netip.AddrPort, now time.Time, body []byte) {
	run, dir := binary.BigEndian.Uint32(body), body[4]
	bps := binary.BigEndian.Uint64(body[5:])
	d := time.Duration(binary.BigEndian.Uint32(body[13:])) * time.Millisecond
	if dir > dirDown || bps == 0 || bps > MaxRate || d <= 0 || d > MaxDuration {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if ts := s.test; ts != nil {
		same := ts.id == id && ts.from == from
		if !same && now.Sub(ts.seen) < testTimeout {
			s.reply(from, encode(msgBusy, id))
			return
		}
		if same && ts.run == run { // our answer was lost
			ts.seen = now
			s.reply(from, encode(msgStarted, id, run))
			return
		}
		s.endLocked()
	}
	ts := &test{id: id, from: from, seen: now, run: run, dir: dir, cancel: make(chan struct{})}
	s.test = ts
	s.reply(from, encode(msgStarted, id, run))
	if dir != dirDown {
		return
	}
	ts.seen = now.Add(d) // the client is silent while it receives
	go func() {
		n := send(func(p []byte) error { return s.reply(from, p) }, id, run, bps, d, ts.cancel)
		s.mu.Lock()
		ts.sent, ts.done = n, true
		s.mu.Unlock()
	}()
}

// report tells the client what arrived (dirUp) or how many packets were
// sent (dirDown; no answer while they still are).
func (s *Server) report(id uint64, from netip.AddrPort, now time.Time, run uint32) {
	s.mu.Lock()
	defer s.mu.Unlock()
	ts := s.test
	if ts == nil || ts.id != id || ts.from != from || ts.run != run {
		return
	}
	ts.seen = now
	if ts.dir == dirDown {
		if ts.done {
			s.reply(from, encode(msgReport, id, run, uint64(ts.sent), uint64(0), uint64(0)))
		}
		return
	}
	s.reply(from, encode(msgReport, id, run, ts.recv.packets, ts.recv.bytes, uint64(ts.recv.last.Sub(ts.recv.first))))
}
