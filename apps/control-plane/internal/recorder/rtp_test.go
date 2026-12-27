package recorder

import (
	"math/rand/v2"
	"slices"
	"testing"
	"time"

	"github.com/pion/rtp"
)

const ms = time.Millisecond

func seqs(in []arrived) (out []uint16) {
	for _, p := range in {
		out = append(out, p.SequenceNumber)
	}
	return out
}

func numbered(seq uint16) *rtp.Packet { return &rtp.Packet{Header: rtp.Header{SequenceNumber: seq}} }

func TestPacketsComeOutInOrder(t *testing.T) {
	var r reorder
	var got []uint16
	for i, seq := range []uint16{65533, 65535, 65534, 65534, 0, 3, 1, 2, 65535} { // around the end of the count
		got = append(got, seqs(r.add(numbered(seq), time.Duration(i)*ms))...)
	}
	if want := []uint16{65533, 65534, 65535, 0, 1, 2, 3}; !slices.Equal(got, want) {
		t.Fatalf("got %v, want %v", got, want)
	}
}

func TestALostPacketIsWaitedForAndGivenUp(t *testing.T) {
	var r reorder
	r.add(numbered(10), 0)
	if out := r.add(numbered(13), 20*ms); out != nil {
		t.Fatalf("%v came before what is missing", seqs(out))
	}
	r.add(numbered(14), 40*ms)
	if out := r.due(20*ms + reorderWait - ms); out != nil {
		t.Fatalf("gave up too early: %v", seqs(out))
	}
	out := r.due(20*ms + reorderWait)
	if !slices.Equal(seqs(out), []uint16{13, 14}) || out[0].lost != 2 || out[1].lost != 0 {
		t.Fatalf("got %v, lost %d before them", seqs(out), out[0].lost)
	}
	if out := r.add(numbered(11), time.Second); out != nil {
		t.Fatalf("%v came too late", seqs(out))
	}
	if out := r.add(numbered(40000), time.Second); len(out) != 1 || out[0].lost == 0 {
		t.Fatalf("a new count: %v", seqs(out))
	}
	if out := r.add(numbered(40001), time.Second); len(out) != 1 || out[0].lost != 0 {
		t.Fatalf("after a new count: %v", seqs(out))
	}
}

func TestTheClockIsSteadyWhilePacketsAreNot(t *testing.T) {
	random := rand.New(rand.NewPCG(1, 2))
	c := clock{rate: sampleRate}
	// The sender's clock is 100 ppm fast, the network is up to 80 ms late, and
	// the count goes round at its end.
	stamp, last := uint32(1<<32-5*sampleRate), int64(0)
	jumps := 0
	for i := range 50 * 60 * 30 {
		sent := time.Duration(i) * 20 * ms
		late := time.Duration(random.IntN(80)) * ms
		at := c.at(stamp, 10*time.Second+sent-sent/10_000+late)
		stamp += frameSamples
		if i > 0 && at-last != frameSamples {
			jumps++
		}
		last = at
		off := time.Duration(at)*time.Second/sampleRate - (10*time.Second + sent - sent/10_000)
		if i > 200 && (off < -30*ms || off > 60*ms) {
			t.Fatalf("after %v the clock is off by %v", sent, off)
		}
	}
	// 30 minutes drift apart by 180 ms.
	if jumps > 12 {
		t.Errorf("the clock was set %d times", jumps)
	}
}

func TestTheClockFollowsAPause(t *testing.T) {
	c := clock{rate: videoRate}
	c.at(1000, time.Second)
	// The count stood still while the sender was silent for a minute.
	if at := c.at(1000+3000, 61*time.Second); at != 61*videoRate {
		t.Fatalf("at %d, want %d", at, 61*videoRate)
	}
	if at := c.at(1000+6000, 61*time.Second+33*ms); at != 61*videoRate+3000 {
		t.Fatalf("then at %d", at)
	}
}

// picture returns a VP8 frame as packets of up to 10 bytes.
func picture(seq *uint16, stamp uint32, key bool, size int) (out []*rtp.Packet) {
	data := make([]byte, size)
	if key {
		copy(data, []byte{0, 0, 0, 0x9d, 0x01, 0x2a, 0x80, 0x02, 0x68, 0x01}) // 640 x 360
	} else {
		data[0] = 1
	}
	for first := true; len(data) > 0; first = false {
		n := min(10, len(data))
		descriptor := byte(0)
		if first {
			descriptor = 0x10
		}
		out = append(out, &rtp.Packet{
			Header:  rtp.Header{SequenceNumber: *seq, Timestamp: stamp, Marker: n == len(data)},
			Payload: append([]byte{descriptor}, data[:n]...),
		})
		data = data[n:]
		*seq++
	}
	return out
}

func TestPicturesAreWholeAndWaitForAKeyframeAfterALoss(t *testing.T) {
	a := newAssembler()
	var in reorder
	var seq uint16
	var got []int
	add := func(at time.Duration, packets []*rtp.Packet) {
		for _, p := range packets {
			for _, p := range in.add(p, at) {
				if f, whole := a.add(p); whole {
					got = append(got, len(f.data))
					if f.key && (f.width != 640 || f.height != 360) {
						t.Errorf("a keyframe of %dx%d", f.width, f.height)
					}
				}
			}
		}
	}
	add(0, picture(&seq, 0, false, 30)) // nothing to draw it on
	add(33*ms, picture(&seq, 3000, true, 45))
	add(66*ms, picture(&seq, 6000, false, 31))
	torn := picture(&seq, 9000, false, 32)
	add(100*ms, slices.Delete(torn, 1, 2))
	add(600*ms, picture(&seq, 12000, false, 33)) // by now the missing one is given up
	add(1100*ms, picture(&seq, 15000, false, 34))
	if !a.waiting {
		t.Error("does not ask for a keyframe")
	}
	add(1200*ms, picture(&seq, 18000, true, 46))
	add(1233*ms, picture(&seq, 21000, false, 35))
	if want := []int{45, 31, 46, 35}; !slices.Equal(got, want) {
		t.Fatalf("got frames of %v bytes, want %v", got, want)
	}
}
