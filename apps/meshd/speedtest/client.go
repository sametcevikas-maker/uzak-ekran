package speedtest

import (
	"context"
	"encoding/binary"
	"errors"
	"math/rand/v2"
	"net"
	"net/netip"
	"slices"
	"sync"
	"time"
)

// Result is what a test measured. Down is towards the node that ran it.
type Result struct {
	Down Direction `json:"down"`
	Up   Direction `json:"up"`
	// IdleMs is the round trip without load (median).
	IdleMs float64 `json:"idle_ms"`
}

// Direction is the result in one direction.
type Direction struct {
	// Mbps is the rate that arrived in the final run.
	Mbps float64 `json:"mbps"`
	// LossPercent of the final run's packets did not arrive.
	LossPercent float64 `json:"loss_percent"`
	// LoadedMs is the round trip during the final run (median).
	LoadedMs float64 `json:"loaded_ms"`
	// AtLimit: the test's own ceiling (MaxRate) was reached, not the path's.
	AtLimit bool `json:"at_limit,omitempty"`
}

// Errors of Run.
var (
	ErrNoAnswer = errors.New("the peer's speed test does not answer (older meshd, ACL without udp/41113, or no path)")
	ErrBusy     = errors.New("the peer is already in a speed test with another node")
)

const (
	firstRate = 4_000_000
	rampTime  = 500 * time.Millisecond
	finalTime = 2 * time.Second
	// maxLoss: a run that loses more than this went too fast.
	maxLoss = 0.03
	// answerTimeout bounds each question to the server, retryEvery is when
	// it is asked again.
	answerTimeout = 4 * time.Second
	retryEvery    = 400 * time.Millisecond
)

type client struct {
	pc     net.PacketConn
	server netip.AddrPort
	id     uint64
	cookie []byte
	run    uint32
	stop   <-chan struct{}

	mu      sync.Mutex
	recv    counter // packets of run (dirDown)
	answers chan answer
	rtts    []time.Duration
	started time.Time // of the echo clock
}

type answer struct {
	t    msgType
	body []byte
}

// Run tests the path to the node whose server listens at addr. pc is a
// socket on this node's mesh side; Run closes it.
func Run(ctx context.Context, pc net.PacketConn, server netip.AddrPort) (*Result, error) {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	c := &client{pc: pc, server: server, id: rand.Uint64(), stop: ctx.Done(), answers: make(chan answer, 16), started: time.Now()}
	done := make(chan struct{})
	go func() {
		defer close(done)
		c.readLoop()
	}()
	defer func() {
		if c.cookie != nil {
			c.write(encode(msgBye, c.id, c.cookie))
		}
		pc.Close()
		<-done
	}()

	hello := encode(msgHello, c.id)
	hello = append(hello, make([]byte, helloLen-len(hello))...)
	a, err := c.ask(ctx, hello, msgWelcome, 0)
	if err != nil {
		return nil, err
	}
	c.cookie = a.body

	res := &Result{}
	if res.IdleMs, err = c.idle(ctx); err != nil {
		return nil, err
	}
	if res.Down, err = c.measure(ctx, dirDown); err != nil {
		return nil, err
	}
	if res.Up, err = c.measure(ctx, dirUp); err != nil {
		return nil, err
	}
	return res, nil
}

func (c *client) write(b []byte) error {
	_, err := c.pc.WriteTo(b, net.UDPAddrFromAddrPort(c.server))
	return err
}

func (c *client) readLoop() {
	buf := make([]byte, 2048)
	for {
		n, from, err := c.pc.ReadFrom(buf)
		if err != nil {
			return
		}
		if ua, ok := from.(*net.UDPAddr); !ok || ua.AddrPort().Addr().Unmap() != c.server.Addr() || ua.AddrPort().Port() != c.server.Port() {
			continue
		}
		t, id, body, ok := decode(buf[:n])
		if !ok || id != c.id {
			continue
		}
		now := time.Now()
		switch t {
		case msgData:
			c.mu.Lock()
			if len(body) >= 4 && binary.BigEndian.Uint32(body) == c.run {
				c.recv.add(n, now)
			}
			c.mu.Unlock()
		case msgEchoed:
			if len(body) == 8 {
				sent := time.Duration(binary.BigEndian.Uint64(body))
				c.mu.Lock()
				c.rtts = append(c.rtts, now.Sub(c.started)-sent)
				c.mu.Unlock()
			}
		default:
			select {
			case c.answers <- answer{t, slices.Clone(body)}:
			default:
			}
		}
	}
}

// ask sends q until an answer of type want (about run, if not zero) comes.
func (c *client) ask(ctx context.Context, q []byte, want msgType, run uint32) (answer, error) {
	deadline := time.After(answerTimeout)
	retry := time.NewTicker(retryEvery)
	defer retry.Stop()
	if err := c.write(q); err != nil {
		return answer{}, err
	}
	failed := ErrNoAnswer
	for {
		select {
		case <-ctx.Done():
			return answer{}, ctx.Err()
		case <-deadline:
			return answer{}, failed
		case <-retry.C:
			if err := c.write(q); err != nil {
				return answer{}, err
			}
		case a := <-c.answers:
			switch {
			case a.t == msgBusy:
				// Keep asking: a client that went away blocks the server
				// for less than answerTimeout.
				failed = ErrBusy
			case a.t != want:
			case want == msgWelcome && len(a.body) == cookieLen:
				return a, nil
			case want == msgStarted && len(a.body) == 4 && binary.BigEndian.Uint32(a.body) == run:
				return a, nil
			case want == msgReport && len(a.body) == 28 && binary.BigEndian.Uint32(a.body) == run:
				return a, nil
			}
		}
	}
}

func (c *client) echo() {
	c.write(encode(msgEcho, c.id, c.cookie, uint64(time.Since(c.started))))
}

// takeRTT returns the median round trip collected since the last call, in ms.
func (c *client) takeRTT() float64 {
	c.mu.Lock()
	defer c.mu.Unlock()
	r := c.rtts
	c.rtts = nil
	if len(r) == 0 {
		return 0
	}
	slices.Sort(r)
	return float64(r[len(r)/2].Microseconds()) / 1000
}

func sleep(ctx context.Context, d time.Duration) error {
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-time.After(d):
		return nil
	}
}

func (c *client) idle(ctx context.Context) (float64, error) {
	for range 8 {
		c.echo()
		if err := sleep(ctx, 100*time.Millisecond); err != nil {
			return 0, err
		}
	}
	if err := sleep(ctx, 400*time.Millisecond); err != nil {
		return 0, err
	}
	return c.takeRTT(), nil
}

// outcome of one run.
type outcome struct {
	bps    float64 // arrival rate
	loss   float64 // 0..1
	loaded float64 // ms
}

// runOnce sends at bps for d in the given direction.
func (c *client) runOnce(ctx context.Context, dir byte, bps uint64, d time.Duration) (outcome, error) {
	c.mu.Lock()
	c.run++
	run := c.run
	c.recv = counter{}
	c.mu.Unlock()
	c.takeRTT()
	start := encode(msgStart, c.id, c.cookie, run, dir, bps, uint32(d.Milliseconds()))
	if _, err := c.ask(ctx, start, msgStarted, run); err != nil {
		return outcome{}, err
	}

	// Round trips while the link is loaded.
	echoDone, echoStop := make(chan struct{}), make(chan struct{})
	go func() {
		defer close(echoDone)
		t := time.NewTicker(50 * time.Millisecond)
		defer t.Stop()
		for {
			select {
			case <-echoStop:
				return
			case <-t.C:
				c.echo()
			}
		}
	}()
	var sent uint64
	var err error
	if dir == dirUp {
		sent = uint64(send(c.write, c.id, run, bps, d, c.stop))
	} else {
		err = sleep(ctx, d)
	}
	close(echoStop)
	<-echoDone
	if err == nil {
		err = c.settle(ctx, dir)
	}
	if err != nil {
		return outcome{}, err
	}
	a, err := c.ask(ctx, encode(msgEnd, c.id, c.cookie, run), msgReport, run)
	if err != nil {
		return outcome{}, err
	}
	packets, bytes := binary.BigEndian.Uint64(a.body[4:]), binary.BigEndian.Uint64(a.body[12:])
	span := time.Duration(binary.BigEndian.Uint64(a.body[20:]))
	if dir == dirDown {
		sent = packets
		c.mu.Lock()
		packets, bytes, span = c.recv.packets, c.recv.bytes, c.recv.last.Sub(c.recv.first)
		c.mu.Unlock()
	}
	o := outcome{bps: rate(packets, bytes, span), loaded: c.takeRTT()}
	if sent > 0 && packets < sent {
		o.loss = 1 - float64(packets)/float64(sent)
	}
	return o, nil
}

// settle lets packets still queued on the path arrive before the run is
// counted.
func (c *client) settle(ctx context.Context, dir byte) error {
	const quiet = 150 * time.Millisecond
	if dir == dirUp {
		return sleep(ctx, 2*quiet)
	}
	for range 10 {
		c.mu.Lock()
		before := c.recv.packets
		c.mu.Unlock()
		if err := sleep(ctx, quiet); err != nil {
			return err
		}
		c.mu.Lock()
		after := c.recv.packets
		c.mu.Unlock()
		if after == before && after > 0 {
			return nil
		}
	}
	return nil
}

// measure doubles the rate until packets are lost or slowed down, then runs
// longer just below what arrived.
func (c *client) measure(ctx context.Context, dir byte) (Direction, error) {
	bps := uint64(firstRate)
	atLimit := false
	for {
		o, err := c.runOnce(ctx, dir, bps, rampTime)
		if err != nil {
			return Direction{}, err
		}
		if o.loss > maxLoss || o.bps < 0.9*float64(bps) {
			bps = max(uint64(o.bps*0.95), firstRate/16)
			break
		}
		if bps == MaxRate {
			atLimit = true
			break
		}
		bps = min(bps*2, MaxRate)
	}
	var o outcome
	for try := 0; ; try++ {
		var err error
		if o, err = c.runOnce(ctx, dir, bps, finalTime); err != nil {
			return Direction{}, err
		}
		if o.loss <= maxLoss || try == 3 {
			break
		}
		atLimit = false
		bps = max(uint64(o.bps*0.9), firstRate/16)
	}
	return Direction{Mbps: o.bps / 1e6, LossPercent: o.loss * 100, LoadedMs: o.loaded, AtLimit: atLimit}, nil
}
