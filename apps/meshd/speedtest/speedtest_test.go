package speedtest

import (
	"context"
	"encoding/binary"
	"errors"
	"net"
	"net/netip"
	"testing"
	"time"
)

func listen(t *testing.T) (*net.UDPConn, netip.AddrPort) {
	t.Helper()
	c, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	_ = c.SetReadBuffer(4 << 20)
	t.Cleanup(func() { c.Close() })
	return c, c.LocalAddr().(*net.UDPAddr).AddrPort()
}

func serve(t *testing.T, allowed func(netip.Addr) bool) netip.AddrPort {
	t.Helper()
	pc, addr := listen(t)
	go (&Server{Allowed: allowed}).Serve(pc)
	return addr
}

// bottleneck relays between one client and server at most bps in each
// direction, dropping what its short queue cannot hold.
func bottleneck(t *testing.T, server netip.AddrPort, bps float64) netip.AddrPort {
	t.Helper()
	front, addr := listen(t)
	back, _ := listen(t)
	type pkt struct {
		b  []byte
		to netip.AddrPort
	}
	pump := func(from, out *net.UDPConn, dst func() netip.AddrPort, seen func(netip.AddrPort)) {
		q := make(chan pkt, 40)
		go func() {
			next := time.Now()
			for p := range q {
				// A little credit makes up for sleeps that take too long.
				if floor := time.Now().Add(-10 * time.Millisecond); next.Before(floor) {
					next = floor
				}
				next = next.Add(time.Duration(float64(len(p.b)*8) / bps * 1e9))
				time.Sleep(time.Until(next))
				out.WriteToUDPAddrPort(p.b, p.to)
			}
		}()
		defer close(q)
		for {
			b := make([]byte, 2048)
			n, src, err := from.ReadFromUDPAddrPort(b)
			if err != nil {
				return
			}
			seen(src)
			select {
			case q <- pkt{b[:n], dst()}:
			default:
			}
		}
	}
	client := make(chan netip.AddrPort, 1)
	var known netip.AddrPort
	go pump(front, back, func() netip.AddrPort { return server }, func(a netip.AddrPort) {
		select {
		case client <- a:
		default:
		}
	})
	go pump(back, front, func() netip.AddrPort {
		if !known.IsValid() {
			known = <-client
		}
		return known
	}, func(netip.AddrPort) {})
	return addr
}

func TestFindsTheBottleneck(t *testing.T) {
	t.Parallel()
	const limit = 30e6
	addr := bottleneck(t, serve(t, nil), limit)
	pc, _ := listen(t)
	start := time.Now()
	res, err := Run(t.Context(), pc, addr)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("%.1fs: %+v", time.Since(start).Seconds(), *res)
	for name, d := range map[string]Direction{"down": res.Down, "up": res.Up} {
		if d.Mbps < 0.6*limit/1e6 || d.Mbps > 1.1*limit/1e6 {
			t.Errorf("%s: %.1f Mbit/s through a %.0f Mbit/s bottleneck", name, d.Mbps, limit/1e6)
		}
		if d.AtLimit {
			t.Errorf("%s: claims to have reached the test's ceiling", name)
		}
	}
	if res.IdleMs <= 0 || res.Down.LoadedMs <= 0 {
		t.Errorf("round trips not measured: %+v", *res)
	}
}

func TestNoAnswer(t *testing.T) {
	t.Parallel()
	_, silent := listen(t)
	pc, _ := listen(t)
	if _, err := Run(t.Context(), pc, silent); !errors.Is(err, ErrNoAnswer) {
		t.Fatalf("err = %v, want ErrNoAnswer", err)
	}
}

func TestStrangersAreIgnored(t *testing.T) {
	addr := serve(t, func(netip.Addr) bool { return false })
	pc, _ := listen(t)
	pc.WriteToUDPAddrPort(append(encode(msgHello, 1), make([]byte, helloLen)...), addr)
	if b := read(pc, 300*time.Millisecond); b != nil {
		t.Fatalf("answered a stranger: %x", b)
	}
}

func read(pc *net.UDPConn, d time.Duration) []byte {
	pc.SetReadDeadline(time.Now().Add(d))
	b := make([]byte, 2048)
	n, err := pc.Read(b)
	if err != nil {
		return nil
	}
	return b[:n]
}

// hello returns the cookie the server gives pc for test id.
func hello(t *testing.T, pc *net.UDPConn, addr netip.AddrPort, id uint64) []byte {
	t.Helper()
	q := encode(msgHello, id)
	q = append(q, make([]byte, helloLen-len(q))...)
	pc.WriteToUDPAddrPort(q, addr)
	ans := read(pc, time.Second)
	typ, gotID, cookie, ok := decode(ans)
	if !ok || typ != msgWelcome || gotID != id || len(cookie) != cookieLen {
		t.Fatalf("bad Welcome: %x", ans)
	}
	if len(ans) > len(q) {
		t.Fatalf("the answer to an unproven address is larger (%d) than the question (%d)", len(ans), len(q))
	}
	return cookie
}

func TestStartNeedsTheCookieOfThisAddress(t *testing.T) {
	addr := serve(t, nil)
	victim, _ := listen(t)
	attacker, _ := listen(t)
	cookie := hello(t, attacker, addr, 7)
	start := encode(msgStart, 7, cookie, uint32(1), dirDown, uint64(firstRate), uint32(100))

	// The attacker's cookie does not work from another address, nor does a
	// made-up one, nor a short Hello.
	victim.WriteToUDPAddrPort(start, addr)
	victim.WriteToUDPAddrPort(encode(msgStart, 7, make([]byte, cookieLen), uint32(1), dirDown, uint64(firstRate), uint32(100)), addr)
	victim.WriteToUDPAddrPort(encode(msgHello, 7), addr)
	if b := read(victim, 300*time.Millisecond); b != nil {
		t.Fatalf("server answered without proof of address: %x", b)
	}
	attacker.WriteToUDPAddrPort(start, addr)
	if typ, _, _, _ := decode(read(attacker, time.Second)); typ != msgStarted {
		t.Fatalf("type %d, want Started", typ)
	}
}

func TestServerRefusesExcessiveRuns(t *testing.T) {
	addr := serve(t, nil)
	pc, _ := listen(t)
	cookie := hello(t, pc, addr, 9)
	for _, q := range [][]byte{
		encode(msgStart, 9, cookie, uint32(1), dirDown, uint64(MaxRate+1), uint32(100)),
		encode(msgStart, 9, cookie, uint32(1), dirDown, uint64(firstRate), uint32(MaxDuration.Milliseconds()+1)),
		encode(msgStart, 9, cookie, uint32(1), dirDown, uint64(0), uint32(100)),
		encode(msgStart, 9, cookie, uint32(1), byte(2), uint64(firstRate), uint32(100)),
	} {
		pc.WriteToUDPAddrPort(q, addr)
	}
	if b := read(pc, 300*time.Millisecond); b != nil {
		t.Fatalf("server started an excessive run: %x", b)
	}
}

func TestOneClientAtATime(t *testing.T) {
	t.Parallel()
	addr := serve(t, nil)
	a, _ := listen(t)
	b, _ := listen(t)
	a.WriteToUDPAddrPort(encode(msgStart, 1, hello(t, a, addr, 1), uint32(1), dirUp, uint64(firstRate), uint32(100)), addr)
	if typ, _, _, _ := decode(read(a, time.Second)); typ != msgStarted {
		t.Fatalf("type %d, want Started", typ)
	}
	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	go func() { // a's test goes on
		for sleep(ctx, 100*time.Millisecond) == nil {
			a.WriteToUDPAddrPort(encode(msgData, 1, uint32(1), uint32(0)), addr)
		}
	}()
	if _, err := Run(ctx, b, addr); !errors.Is(err, ErrBusy) {
		t.Fatalf("err = %v, want ErrBusy", err)
	}
}

func TestAbandonedTestFreesTheServer(t *testing.T) {
	t.Parallel()
	addr := serve(t, nil)
	a, _ := listen(t)
	a.WriteToUDPAddrPort(encode(msgStart, 1, hello(t, a, addr, 1), uint32(1), dirUp, uint64(firstRate), uint32(100)), addr)
	read(a, time.Second)
	b, _ := listen(t)
	c := &client{pc: b, server: addr, id: 2, stop: t.Context().Done(), answers: make(chan answer, 16), started: time.Now()}
	c.cookie = hello(t, b, addr, 2)
	b.SetReadDeadline(time.Time{})
	go c.readLoop()
	if _, err := c.runOnce(t.Context(), dirUp, firstRate, 100*time.Millisecond); err != nil {
		t.Fatalf("server still taken by a client that went away: %v", err)
	}
}

func TestFinishedTestFreesTheServer(t *testing.T) {
	addr := serve(t, nil)
	a, _ := listen(t)
	b, _ := listen(t)
	cookie := hello(t, a, addr, 1)
	a.WriteToUDPAddrPort(encode(msgStart, 1, cookie, uint32(1), dirUp, uint64(firstRate), uint32(100)), addr)
	read(a, time.Second)
	a.WriteToUDPAddrPort(encode(msgBye, 1, cookie), addr)
	b.WriteToUDPAddrPort(encode(msgStart, 2, hello(t, b, addr, 2), uint32(1), dirUp, uint64(firstRate), uint32(100)), addr)
	if typ, _, _, _ := decode(read(b, time.Second)); typ != msgStarted {
		t.Fatalf("type %d, want Started", typ)
	}
}

func TestReportCountsOnlyThisRun(t *testing.T) {
	addr := serve(t, nil)
	pc, _ := listen(t)
	cookie := hello(t, pc, addr, 3)
	pc.WriteToUDPAddrPort(encode(msgStart, 3, cookie, uint32(2), dirUp, uint64(firstRate), uint32(100)), addr)
	read(pc, time.Second)
	for _, run := range []uint32{1, 2, 2, 3} { // 1 and 3 are not this run
		pc.WriteToUDPAddrPort(encode(msgData, 3, run, uint32(0)), addr)
	}
	pc.WriteToUDPAddrPort(encode(msgEnd, 3, cookie, uint32(2)), addr)
	typ, _, body, _ := decode(read(pc, time.Second))
	if typ != msgReport || len(body) != 28 {
		t.Fatalf("type %d with %d bytes, want Report", typ, len(body))
	}
	if n := binary.BigEndian.Uint64(body[4:]); n != 2 {
		t.Fatalf("counted %d packets, want 2", n)
	}
}

func TestRate(t *testing.T) {
	// 11 packets of 1250 bytes over 10 ms: 10 packet times of 1 ms each.
	if got := rate(11, 11*1250, 10*time.Millisecond); got < 9.99e6 || got > 10.01e6 {
		t.Fatalf("rate = %v, want 10 Mbit/s", got)
	}
	if rate(1, 1250, 0) != 0 {
		t.Fatal("one packet has no rate")
	}
}
