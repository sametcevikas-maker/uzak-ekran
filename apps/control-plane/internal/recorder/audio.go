package recorder

import (
	"math"
	"time"

	"github.com/pion/opus"
)

const (
	sampleRate   = 48000
	frameSamples = 960 // 20 ms
	frameTime    = 20 * time.Millisecond
	audioBitrate = 64000
	// encoderDelay is how many samples late the encoder's sound comes out.
	encoderDelay = 120

	// mixDelay is how long the mix waits for everybody's packets.
	mixDelay = time.Second
	// maxPacket is the longest an Opus packet can be: 120 ms.
	maxPacket = 5760
	// maxConceal is how many lost packets are filled in rather than left silent.
	maxConceal = 3
)

// voice is one track's sound, on its way into the mix.
type voice struct {
	clock   clock
	decoder opus.Decoder
	pcm     []float32 // decoded and not mixed yet
	start   int64     // the recording's sample that pcm begins with
	last    int       // samples in the last packet
	out     []float32
}

// newVoice returns one for sound from the recording's sample start on.
func newVoice(start int64) (*voice, error) {
	decoder, err := opus.NewDecoderWithOutput(sampleRate, 1)
	if err != nil {
		return nil, err
	}
	return &voice{clock: clock{rate: sampleRate}, decoder: decoder, start: start, out: make([]float32, maxPacket)}, nil
}

// add decodes a packet. Packets have to come in order.
func (v *voice) add(p arrived) {
	if len(p.Payload) == 0 {
		return
	}
	at := v.clock.at(p.Timestamp, p.at)
	if p.lost > 0 && p.lost <= maxConceal && v.last > 0 {
		hidden := make([]int16, v.last)
		for i := p.lost; i > 0; i-- {
			if v.decoder.DecodePLC(hidden) != nil {
				break
			}
			for j, s := range hidden {
				v.out[j] = float32(s) / (1 << 15)
			}
			v.put(at-int64(i*v.last), v.out[:v.last])
		}
	}
	n, err := v.decoder.DecodeToFloat32(p.Payload, v.out)
	if err != nil || n == 0 {
		return // broken: silence
	}
	v.last = n
	v.put(at, v.out[:n])
}

// put lays samples where they belong. What was mixed already is dropped.
func (v *voice) put(at int64, pcm []float32) {
	if late := v.start - at; late > 0 {
		if late >= int64(len(pcm)) {
			return
		}
		at, pcm = v.start, pcm[late:]
	}
	from := at - v.start
	if from > 10*sampleRate {
		return // no packet is from that far ahead
	}
	if missing := from + int64(len(pcm)) - int64(len(v.pcm)); missing > 0 {
		v.pcm = append(v.pcm, make([]float32, missing)...)
	}
	copy(v.pcm[from:], pcm)
}

// mixInto adds the track's next samples to a mix that begins at a sample.
func (v *voice) mixInto(mix []float32, at int64) {
	if skip := at - v.start; skip > 0 {
		v.pcm = v.pcm[min(skip, int64(len(v.pcm))):]
		v.start = at
	}
	if from := v.start - at; from < int64(len(mix)) {
		for i, s := range v.pcm[:min(len(v.pcm), len(mix)-int(from))] {
			mix[int(from)+i] += s
		}
	}
}

// mixer makes one track of everybody's sound.
type mixer struct {
	encoder *opus.Encoder
	next    int64 // the sample that the next frame begins with
	mix     []float32
	out     []byte
}

func newMixer() (*mixer, error) {
	encoder, err := opus.NewEncoder(opus.WithSampleRate(sampleRate), opus.WithChannels(1),
		opus.WithBitrate(audioBitrate), opus.WithVBR(true))
	if err != nil {
		return nil, err
	}
	return &mixer{encoder: encoder, mix: make([]float32, frameSamples), out: make([]byte, 1500)}, nil
}

// at is when the next frame begins.
func (m *mixer) at() time.Duration { return time.Duration(m.next) * time.Second / sampleRate }

// frame mixes and encodes the next 20 ms. The result is good until the next call.
func (m *mixer) frame(voices []*voice) ([]byte, error) {
	clear(m.mix)
	for _, v := range voices {
		v.mixInto(m.mix, m.next)
	}
	m.next += frameSamples
	for i, s := range m.mix {
		m.mix[i] = limit(s)
	}
	n, err := m.encoder.EncodeFloat32(m.mix, m.out)
	return m.out[:n], err
}

// limit bends what is too loud, as when several people talk at once, instead
// of cutting it off, which crackles.
func limit(s float32) float32 {
	const knee = 0.7
	size := math.Abs(float64(s))
	if size <= knee {
		return s
	}
	return float32(math.Copysign(knee+(1-knee)*math.Tanh((size-knee)/(1-knee)), float64(s)))
}
