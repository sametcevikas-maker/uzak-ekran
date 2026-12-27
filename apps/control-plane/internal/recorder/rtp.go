package recorder

import (
	"time"

	"github.com/pion/rtp"
	"github.com/pion/rtp/codecs"
)

// reorderWait is how long a missing packet is waited for. Nobody watches live,
// so there is time for one that is sent again.
const reorderWait = 400 * time.Millisecond

// arrived is a packet with its time on the recording's clock.
type arrived struct {
	*rtp.Packet
	at time.Duration
	// lost says how many packets before this one never came.
	lost int
}

// reorder puts a track's packets in their order.
type reorder struct {
	started bool
	next    uint16
	held    map[uint16]arrived
}

// add takes a packet and returns the ones whose turn it is.
func (r *reorder) add(p *rtp.Packet, at time.Duration) []arrived {
	if !r.started {
		r.started, r.next, r.held = true, p.SequenceNumber, map[uint16]arrived{}
	}
	switch ahead := int16(p.SequenceNumber - r.next); {
	case ahead < -1000 || ahead > 1000:
		// Another count: the sender started again.
		clear(r.held)
		r.next = p.SequenceNumber + 1
		return []arrived{{Packet: p, at: at, lost: 1}}
	case ahead < 0:
		return nil // came twice, or too late
	}
	r.held[p.SequenceNumber] = arrived{Packet: p, at: at}
	return r.due(at)
}

// due returns the packets whose turn it is at a time.
func (r *reorder) due(now time.Duration) []arrived {
	out := r.ready(nil, 0)
	for len(r.held) > 0 {
		// Something is missing before all of these.
		first, oldest := uint16(0), now
		nearest := 1 << 16
		for seq, p := range r.held {
			oldest = min(oldest, p.at)
			if ahead := int(seq - r.next); ahead < nearest {
				first, nearest = seq, ahead
			}
		}
		if now-oldest < reorderWait {
			break
		}
		r.next = first
		out = r.ready(out, nearest)
	}
	return out
}

// ready appends the packets that follow without a gap; lost is for the first.
func (r *reorder) ready(out []arrived, lost int) []arrived {
	for {
		p, ok := r.held[r.next]
		if !ok {
			return out
		}
		delete(r.held, r.next)
		p.lost, lost = lost, 0
		out = append(out, p)
		r.next++
	}
}

const (
	clockWindow = 2 * time.Second
	clockSlack  = 25 * time.Millisecond
	clockLate   = 700 * time.Millisecond
	clockEarly  = 100 * time.Millisecond
)

// clock turns a track's RTP timestamps into the recording's time, counted in
// the track's own ticks. Packets come with delays that vary; the shortest seen
// lately counts, so that picture and sound flow evenly and stay together even
// when the sender's clock runs a little faster or slower.
type clock struct {
	rate    int64 // ticks a second
	started bool
	last    uint32
	ticks   int64 // since the first packet
	base    int64 // the recording's time of the first packet
	low     int64 // the smallest base that a packet of this window asked for
	window  time.Duration
}

func (c *clock) at(timestamp uint32, arrival time.Duration) int64 {
	now := int64(arrival) * c.rate / int64(time.Second)
	if !c.started {
		*c = clock{rate: c.rate, started: true, last: timestamp, base: now, low: now, window: arrival}
		return now
	}
	c.ticks += int64(int32(timestamp - c.last))
	c.last = timestamp

	base := now - c.ticks
	in := func(d time.Duration) int64 { return int64(d) * c.rate / int64(time.Second) }
	if base > c.base+in(clockLate) || base < c.base-in(clockEarly) {
		// The sender paused, or counts from elsewhere.
		c.base, c.low, c.window = base, base, arrival
	}
	c.low = min(c.low, base)
	if arrival-c.window >= clockWindow {
		if d := c.low - c.base; d > in(clockSlack) || d < -in(clockSlack) {
			c.base = c.low
		}
		c.low, c.window = base, arrival
	}
	return c.base + c.ticks
}

// frame is a whole picture.
type frame struct {
	at            time.Duration
	key           bool
	width, height int // of a keyframe
	data          []byte
}

// assembler puts VP8 frames together from a track's packets, in order. After
// a loss it gives nothing until the next keyframe: what comes before that
// would be drawn on top of the wrong picture.
type assembler struct {
	clock   clock
	open    bool
	stamp   uint32
	at      time.Duration
	data    []byte
	waiting bool // for a keyframe
}

func newAssembler() *assembler {
	return &assembler{clock: clock{rate: videoRate}, waiting: true}
}

const videoRate = 90000

func (a *assembler) add(p arrived) (f frame, whole bool) {
	if p.lost > 0 {
		a.open, a.waiting = false, true
	}
	var vp8 codecs.VP8Packet
	data, err := vp8.Unmarshal(p.Payload)
	if err != nil || len(data) == 0 {
		return frame{}, false // padding: LiveKit sends some to measure the network
	}
	if first := vp8.S == 1 && vp8.PID == 0; first {
		at := a.clock.at(p.Timestamp, p.at)
		a.open, a.stamp, a.data = true, p.Timestamp, nil
		a.at = time.Duration(at) * time.Second / videoRate
	} else if !a.open || p.Timestamp != a.stamp {
		a.open, a.waiting = false, true
		return frame{}, false
	}
	a.data = append(a.data, data...)
	if !p.Marker {
		return frame{}, false
	}
	a.open = false
	f = frame{at: a.at, data: a.data}
	f.key, f.width, f.height = keyframe(a.data)
	if a.waiting && !f.key {
		return frame{}, false
	}
	a.waiting = false
	return f, true
}

// keyframe reads a VP8 frame's header (RFC 6386, 9.1).
func keyframe(b []byte) (key bool, width, height int) {
	if len(b) < 10 || b[0]&1 != 0 || b[3] != 0x9d || b[4] != 0x01 || b[5] != 0x2a {
		return false, 0, 0
	}
	return true, (int(b[6]) | int(b[7])<<8) & 0x3fff, (int(b[8]) | int(b[9])<<8) & 0x3fff
}
