package recorder

import (
	"math"
	"testing"
	"time"

	"github.com/pion/opus"
	"github.com/pion/rtp"
)

// tone returns the Opus packets of a steady tone, 20 ms each.
func tone(t *testing.T, hz float64, channels, packets int) []*rtp.Packet {
	t.Helper()
	e, err := opus.NewEncoder(opus.WithSampleRate(sampleRate), opus.WithChannels(channels), opus.WithBitrate(64000))
	if err != nil {
		t.Fatal(err)
	}
	var out []*rtp.Packet
	pcm, b := make([]float32, frameSamples*channels), make([]byte, 1500)
	for i := range packets {
		for j := range pcm {
			pcm[j] = float32(0.3 * math.Sin(2*math.Pi*hz*float64(i*frameSamples+j/channels)/sampleRate))
		}
		n, err := e.EncodeFloat32(pcm, b)
		if err != nil {
			t.Fatal(err)
		}
		out = append(out, &rtp.Packet{
			Header:  rtp.Header{SequenceNumber: uint16(i), Timestamp: uint32(i * frameSamples)},
			Payload: append([]byte(nil), b[:n]...),
		})
	}
	return out
}

// loudness is how much of a tone is in some sound.
func loudness(pcm []float32, hz float64) float64 {
	var re, im float64
	for i, s := range pcm {
		sin, cos := math.Sincos(2 * math.Pi * hz * float64(i) / sampleRate)
		re, im = re+float64(s)*cos, im+float64(s)*sin
	}
	return 2 * math.Hypot(re, im) / float64(len(pcm))
}

func newTestMixer(t *testing.T, voices int) (*mixer, []*voice) {
	t.Helper()
	m, err := newMixer()
	if err != nil {
		t.Fatal(err)
	}
	var out []*voice
	for range voices {
		v, err := newVoice(0)
		if err != nil {
			t.Fatal(err)
		}
		out = append(out, v)
	}
	return m, out
}

// mixed runs the mix and decodes it again.
func mixed(t *testing.T, m *mixer, voices []*voice, length time.Duration) []float32 {
	t.Helper()
	d, err := opus.NewDecoderWithOutput(sampleRate, 1)
	if err != nil {
		t.Fatal(err)
	}
	var out []float32
	for m.at() < length {
		b, err := m.frame(voices)
		if err != nil {
			t.Fatal(err)
		}
		pcm := make([]float32, frameSamples)
		if n, err := d.DecodeToFloat32(b, pcm); err != nil || n != frameSamples {
			t.Fatalf("decoded %d samples, %v", n, err)
		}
		out = append(out, pcm...)
	}
	return out
}

func second(pcm []float32, from float64) []float32 {
	return pcm[int(from*sampleRate):int((from+0.2)*sampleRate)]
}

func TestEverybodyIsInTheMixWhereTheyBelong(t *testing.T) {
	m, voices := newTestMixer(t, 2)
	for i, p := range tone(t, 440, 1, 50) { // the first second
		voices[0].add(arrived{Packet: p, at: time.Duration(i) * frameTime})
	}
	for i, p := range tone(t, 1000, 2, 50) { // from half a second on, in stereo
		voices[1].add(arrived{Packet: p, at: 500*ms + time.Duration(i)*frameTime})
	}
	pcm := mixed(t, m, voices, 2*time.Second)
	for _, c := range []struct {
		from      float64
		low, high bool
	}{{0.2, true, false}, {0.7, true, true}, {1.2, false, true}, {1.7, false, false}} {
		low, high := loudness(second(pcm, c.from), 440), loudness(second(pcm, c.from), 1000)
		if (low > 0.2) != c.low || (high > 0.2) != c.high || !c.low && low > 0.02 || !c.high && high > 0.02 {
			t.Errorf("at %.1f s: 440 Hz %.2f, 1000 Hz %.2f; want %v, %v", c.from, low, high, c.low, c.high)
		}
	}
}

func TestSomebodyWhoComesLaterIsHeard(t *testing.T) {
	m, _ := newTestMixer(t, 0)
	mixed(t, m, nil, 20*time.Second)
	late, err := newVoice(m.next)
	if err != nil {
		t.Fatal(err)
	}
	for i, p := range tone(t, 440, 1, 50) {
		late.add(arrived{Packet: p, at: 20*time.Second + 200*ms + time.Duration(i)*frameTime})
	}
	pcm := mixed(t, m, []*voice{late}, 21*time.Second)
	if l := loudness(second(pcm, 0.5), 440); l < 0.2 {
		t.Errorf("is as loud as %.2f", l)
	}
}

func TestALostPacketLeavesNoHole(t *testing.T) {
	m, voices := newTestMixer(t, 1)
	lost := 0
	for i, p := range tone(t, 440, 1, 60) {
		if i == 30 {
			lost = 1
			continue
		}
		voices[0].add(arrived{Packet: p, at: time.Duration(i) * frameTime, lost: lost})
		lost = 0
	}
	pcm := mixed(t, m, voices, time.Second)
	hole := pcm[30*frameSamples+encoderDelay : 31*frameSamples+encoderDelay]
	if l := loudness(hole, 440); l < 0.1 {
		t.Errorf("where a packet was lost it is as loud as %.2f", l)
	}
}

func TestAWrongPacketIsSilence(t *testing.T) {
	m, voices := newTestMixer(t, 1)
	for i, b := range [][]byte{{}, {0xff}, {0xff, 0xff, 0xff}, {3, 0}} {
		voices[0].add(arrived{Packet: &rtp.Packet{Header: rtp.Header{Timestamp: uint32(i * frameSamples)}, Payload: b}, at: time.Duration(i) * frameTime})
	}
	mixed(t, m, voices, 200*ms)
}

func TestTooLoudIsBentNotCut(t *testing.T) {
	last := float32(0)
	for s := float32(0); s < 4; s += 0.01 {
		l := limit(s)
		if l < last || l > 1 || limit(-s) != -l {
			t.Fatalf("limit(%v) = %v after %v", s, l, last)
		}
		last = l
	}
	if limit(0.5) != 0.5 {
		t.Error("changes what is not too loud")
	}
}
