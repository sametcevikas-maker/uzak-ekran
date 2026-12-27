// Package recorder records a LiveKit room into a WebM file (ADR-013). It joins
// the room as a hidden listener, writes the picture of whoever matters right
// now as it comes, without encoding it again, and mixes everybody's sound.
package recorder

import (
	"context"
	_ "embed"
	"errors"
	"fmt"
	"net/url"
	"runtime/debug"
	"slices"
	"strings"
	"time"

	"github.com/pion/rtp"
	"go.uber.org/zap"
)

const (
	// ComputerTrack begins the names of tracks that are a shared computer's
	// screen (panel: lib/computerShare.ts).
	ComputerTrack = "computer:"

	tick = 20 * time.Millisecond
	// The recording ends when nobody has been in the room for this long.
	emptyFor = 10 * time.Second
	// A keyframe is where a player can jump to. Asking for one costs the whole
	// meeting some sharpness for a moment, so not too often.
	keyframeEvery = 15 * time.Second
	askEvery      = time.Second
	// blankEvery is how often the picture for "no picture" is repeated.
	blankEvery = 2 * time.Second
	// A lost connection is tried again for this long.
	reconnectFor   = time.Minute
	reconnectPause = 2 * time.Second
	checkEvery     = 10 * time.Second
	maxMoments     = 5000
	// LiveKit ends a track with some black pictures of this size.
	farewell = 16
)

// blank is a VP8 keyframe that says that all cameras are off.
//
//go:embed blank.vp8
var blank []byte

const blankWidth, blankHeight = 1280, 720

// Why a recording ended.
const (
	EndStopped  = "stopped"
	EndEmpty    = "empty"     // everybody left
	EndClosed   = "closed"    // the meeting was ended
	EndLength   = "length"    // it got too long
	EndDiskFull = "disk_full" // it would have filled the disk
	EndFailed   = "failed"
)

// Moment is a change of what is seen or heard.
type Moment struct {
	AtMs int64 `json:"at_ms"`
	// Kind is "screen", "computer" or "camera" for a new picture, "none" when
	// there is no picture any more, and "speaker" when somebody else talks.
	Kind string `json:"kind"`
	// Who is the person, or the computer's name.
	Who string `json:"who,omitempty"`
}

// Options says what to record.
type Options struct {
	// LiveKitURL is the media server, http or https.
	LiveKitURL *url.URL
	// Token returns one that lets a hidden recorder into the room.
	Token func() (string, error)
	// Path is the file to write. It must not exist.
	Path string
	// MaxLength ends the recording.
	MaxLength time.Duration
	// Full tells whether the disk is too full to go on.
	Full func() bool
	Log  *zap.SugaredLogger
}

// Result is a recording that has ended.
type Result struct {
	Length  time.Duration
	End     string
	Moments []Moment
	Err     error // why End is EndFailed
}

// Recording is one that is under way.
type Recording struct {
	opts    Options
	started time.Time
	calls   chan func() // run by run, which owns everything below
	stop    chan struct{}
	done    chan struct{}
	result  Result

	link      *link
	people    map[string]*person // by sid
	tracks    map[string]*track  // by sid; those that arrive
	order     int
	voices    []*voice
	mixer     *mixer
	file      *webm
	director  director
	wanted    string                   // the track that should be seen
	shown     string                   // the one that is
	pictures  []frame                  // to be written when the sound gets there
	pictureAt time.Duration            // the last one's time
	keyAt     time.Duration            // the last keyframe's
	alone     time.Duration            // since when nobody else is in the room; -1 when somebody is
	talking   map[string]time.Duration // people's sids, and since when
	checked   time.Duration
	end       string
}

type person struct {
	participant
	order map[string]int // of its tracks
}

type track struct {
	sid    string
	ssrc   uint32
	in     reorder
	voice  *voice
	video  *assembler
	paused bool // the server was told not to send it
	asked  time.Duration
}

// Start joins the room and records until Stop, or until the meeting is over.
func Start(ctx context.Context, opts Options) (*Recording, error) {
	r := &Recording{
		opts: opts, calls: make(chan func(), 1024), stop: make(chan struct{}, 1), done: make(chan struct{}),
		alone: -1, pictureAt: -blankEvery,
	}
	var err error
	if r.mixer, err = newMixer(); err != nil {
		return nil, err
	}
	l, err := r.connect(ctx)
	if err != nil {
		return nil, err
	}
	r.started = time.Now()
	if r.file, err = createWebM(opts.Path, blankWidth, blankHeight, r.started); err != nil {
		l.close()
		return nil, err
	}
	r.use(l)
	go r.run()
	return r, nil
}

// StartedAt is when it began.
func (r *Recording) StartedAt() time.Time { return r.started }

// Stop ends the recording. It is finished when Done is closed.
func (r *Recording) Stop() {
	select {
	case r.stop <- struct{}{}:
	default:
	}
}

// Done is closed when the file is complete.
func (r *Recording) Done() <-chan struct{} { return r.done }

// Result is what became of it, once Done is closed.
func (r *Recording) Result() Result { return r.result }

func (r *Recording) now() time.Duration { return time.Since(r.started) }

func (r *Recording) connect(ctx context.Context) (*link, error) {
	token, err := r.opts.Token()
	if err != nil {
		return nil, err
	}
	return connect(ctx, r.opts.LiveKitURL, token, r)
}

// use begins to listen to a new link.
func (r *Recording) use(l *link) {
	r.link, r.people, r.tracks, r.voices = l, map[string]*person{}, map[string]*track{}, nil
	r.talking = map[string]time.Duration{}
	r.shown, r.wanted, r.alone = "", "", -1
	r.meet(l.join.others)
	l.start()
}

// do runs f where everything else runs.
func (r *Recording) do(f func()) {
	select {
	case r.calls <- f:
	case <-r.done:
	}
}

func (r *Recording) run() {
	r.safely(r.listen)
	r.finish()
}

// safely keeps what somebody in the room sends from bringing the whole server
// down, should a decoder not survive it: only this recording ends.
func (r *Recording) safely(f func()) {
	defer func() {
		if p := recover(); p != nil {
			r.opts.Log.Errorw("The recorder panicked", "panic", p, "stack", string(debug.Stack()))
			r.fail(fmt.Errorf("the recorder panicked: %v", p))
		}
	}()
	f()
}

func (r *Recording) listen() {
	r.direct(0) // a file that begins without a picture looks broken in some players
	t := time.NewTicker(tick)
	defer t.Stop()
	for r.end == "" {
		select {
		case f := <-r.calls:
			f()
		case <-t.C:
			r.step(r.now())
		case <-r.stop:
			r.end = EndStopped
		}
	}
}

func (r *Recording) finish() {
	if r.link != nil {
		r.link.close()
	}
	if r.result.Err == nil {
		r.safely(func() {
			now := r.now()
			for _, t := range r.tracks {
				r.take(t, t.in.due(now+reorderWait))
			}
			r.mixTo(now)
		})
	}
	slices.SortStableFunc(r.result.Moments, func(a, b Moment) int { return int(a.AtMs - b.AtMs) })
	length, err := r.file.close()
	r.result.Length, r.result.End = length, r.end
	if err != nil {
		r.result.Err = errors.Join(r.result.Err, err)
		r.result.End = EndFailed
	}
	close(r.done)
}

// fail ends the recording because of an error. What there is so far is kept.
func (r *Recording) fail(err error) {
	if r.end == "" {
		r.end, r.result.Err = EndFailed, err
	}
}

// step is what happens every 20 ms.
func (r *Recording) step(now time.Duration) {
	for _, t := range r.tracks {
		r.take(t, t.in.due(now))
	}
	r.direct(now)
	r.mixTo(now - mixDelay)

	switch {
	case r.alone >= 0 && now-r.alone >= emptyFor:
		r.end = EndEmpty
	case now >= r.opts.MaxLength:
		r.end = EndLength
	case now-r.checked >= checkEvery:
		r.checked = now
		if r.opts.Full() {
			r.end = EndDiskFull
		}
	}
}

// told implements listener.
func (r *Recording) told(l *link, s signal) {
	r.do(func() {
		if l != r.link {
			return
		}
		r.meet(s.update)
		for _, who := range s.speakers {
			if _, already := r.talking[who.participant]; !who.active {
				delete(r.talking, who.participant)
			} else if !already && r.people[who.participant] != nil {
				r.talking[who.participant] = r.now()
			}
		}
		if s.leave != nil && s.leave.final() {
			r.end = EndClosed
		}
	})
}

// meet takes news about the people in the room.
func (r *Recording) meet(people []participant) {
	for _, p := range people {
		if p.sid == r.link.join.self.sid {
			continue
		}
		if p.gone {
			delete(r.people, p.sid)
			delete(r.talking, p.sid)
			continue
		}
		known := r.people[p.sid]
		if known == nil {
			known = &person{order: map[string]int{}}
			r.people[p.sid] = known
		}
		known.participant = p
		for _, t := range p.tracks {
			if _, ok := known.order[t.sid]; !ok {
				r.order++
				known.order[t.sid] = r.order
			}
		}
	}
	switch {
	case len(r.people) > 0:
		r.alone = -1
	case r.alone < 0:
		r.alone = r.now()
	}
}

// track implements listener.
func (r *Recording) track(l *link, sid string, video bool, ssrc uint32) {
	r.do(func() {
		if l != r.link {
			return
		}
		t := &track{sid: sid, ssrc: ssrc, asked: -askEvery}
		if video {
			t.video = newAssembler()
		} else {
			var err error
			if t.voice, err = newVoice(r.mixer.next); err != nil {
				r.fail(err)
				return
			}
			r.voices = append(r.voices, t.voice)
		}
		if old := r.tracks[sid]; old != nil {
			r.drop(old)
		}
		r.tracks[sid] = t
	})
}

// drop forgets a track.
func (r *Recording) drop(t *track) {
	delete(r.tracks, t.sid)
	r.voices = slices.DeleteFunc(r.voices, func(v *voice) bool { return v == t.voice })
	if r.shown == t.sid {
		r.shown = ""
	}
}

// packet implements listener.
func (r *Recording) packet(l *link, sid string, p *rtp.Packet) {
	at := r.now()
	r.do(func() {
		if t := r.tracks[sid]; l == r.link && t != nil {
			r.take(t, t.in.add(p, at))
		}
	})
}

// lost implements listener.
func (r *Recording) lost(l *link, err error) {
	r.do(func() {
		if l != r.link {
			return
		}
		r.opts.Log.Warnw("The recorder lost its connection and tries again", "error", err)
		r.link, r.people, r.tracks, r.voices, r.talking = nil, nil, nil, nil, nil
		r.shown, r.wanted, r.alone = "", "", -1
		go r.reconnect(err)
	})
}

func (r *Recording) reconnect(why error) {
	for deadline := time.Now().Add(reconnectFor); time.Now().Before(deadline); time.Sleep(reconnectPause) {
		select {
		case <-r.done:
			return
		default:
		}
		l, err := r.connect(context.Background())
		if err != nil {
			why = err
			continue
		}
		back := make(chan struct{})
		r.do(func() { r.use(l); close(back) })
		select {
		case <-back:
		case <-r.done:
			l.close()
		}
		return
	}
	r.do(func() { r.fail(why) })
}

// take handles a track's packets.
func (r *Recording) take(t *track, packets []arrived) {
	for _, p := range packets {
		if t.voice != nil {
			t.voice.add(p)
			continue
		}
		f, whole := t.video.add(p)
		if f.key && f.width <= farewell && f.height <= farewell {
			continue
		}
		if !whole || t.sid != r.shown && (t.sid != r.wanted || !f.key) {
			continue
		}
		if t.sid != r.shown {
			r.shown = t.sid
			r.moment(f.at, r.describe(t.sid))
		}
		r.show(f)
	}
}

// show puts a picture into the recording.
func (r *Recording) show(f frame) {
	f.at = max(f.at, r.pictureAt+time.Millisecond, r.file.last)
	r.pictureAt = f.at
	if f.key {
		r.keyAt = f.at
	}
	r.pictures = append(r.pictures, f)
}

// direct sees to it that the right picture comes.
func (r *Recording) direct(now time.Duration) {
	if r.director.listen(r.talking, now) {
		who := r.director.speaker
		r.moment(r.talking[who], Moment{Kind: "speaker", Who: r.people[who].name})
	}
	var cameras []camera
	for _, p := range r.people {
		for _, info := range p.tracks {
			if !info.video || info.muted || r.tracks[info.sid] == nil {
				continue
			}
			cameras = append(cameras, camera{
				sid: info.sid, person: p.sid, order: p.order[info.sid],
				screen: info.source == sourceScreenShare || strings.HasPrefix(info.name, ComputerTrack),
			})
		}
	}
	r.wanted = r.director.choose(cameras, now)
	if r.shown != "" && !slices.ContainsFunc(cameras, func(c camera) bool { return c.sid == r.shown }) {
		r.shown = ""
	}

	for _, t := range r.tracks {
		if t.video == nil {
			continue
		}
		if paused := t.sid != r.wanted && t.sid != r.shown; paused != t.paused {
			t.paused = paused
			r.link.send(trackRequest(t.sid, !paused))
			if !paused {
				t.video.waiting = true // it goes on with something else
			}
		}
		if t.paused || now-t.asked < askEvery {
			continue
		}
		if t.video.waiting || t.sid != r.shown || now-r.keyAt >= keyframeEvery {
			t.asked = now
			r.link.askKeyframe(t.ssrc)
		}
	}

	if r.shown == "" && (now-r.pictureAt >= blankEvery || r.wanted == "" && !r.blank()) {
		if !r.blank() {
			r.moment(now, Moment{Kind: "none"})
		}
		r.show(frame{at: now, key: true, data: blank})
	}
}

// blank tells whether the last picture was the one for no picture.
func (r *Recording) blank() bool {
	for _, m := range slices.Backward(r.result.Moments) {
		if m.Kind != "speaker" {
			return m.Kind == "none"
		}
	}
	return false
}

func (r *Recording) moment(at time.Duration, m Moment) {
	if len(r.result.Moments) < maxMoments {
		m.AtMs = max(at, 0).Milliseconds()
		r.result.Moments = append(r.result.Moments, m)
	}
}

// describe says what a track shows.
func (r *Recording) describe(sid string) Moment {
	for _, p := range r.people {
		for _, t := range p.tracks {
			if t.sid != sid {
				continue
			}
			if name, ok := strings.CutPrefix(t.name, ComputerTrack); ok {
				return Moment{Kind: "computer", Who: name}
			}
			if t.source == sourceScreenShare {
				return Moment{Kind: "screen", Who: p.name}
			}
			return Moment{Kind: "camera", Who: p.name}
		}
	}
	return Moment{Kind: "camera"}
}

// mixTo writes sound, and the pictures that belong to it, up to a time.
func (r *Recording) mixTo(now time.Duration) {
	for r.result.Err == nil && r.mixer.at()+frameTime <= now {
		at := r.mixer.at()
		n := 0
		for ; n < len(r.pictures) && r.pictures[n].at <= at; n++ {
			if err := r.file.write(videoTrack, r.pictures[n].at, r.pictures[n].key, r.pictures[n].data); err != nil {
				r.fail(err)
			}
		}
		r.pictures = r.pictures[n:]
		b, err := r.mixer.frame(r.voices)
		if err == nil {
			err = r.file.write(audioTrack, at, true, b)
		}
		if err != nil {
			r.fail(err)
		}
	}
}
