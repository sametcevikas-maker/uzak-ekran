package recorder

import "time"

const (
	// Somebody counts as the speaker after talking for speakerFor, and a camera
	// is shown for at least shotFor, so that a cough does not cut to anybody.
	speakerFor = 1500 * time.Millisecond
	shotFor    = 3 * time.Second
)

// camera is a picture that can be shown: a person's camera, or a screen.
type camera struct {
	sid    string // the track's
	person string // the sid of who it is from
	screen bool
	order  int // when it came
}

// director chooses whose picture goes into the recording: a shared screen if
// there is one, the latest; otherwise the camera of who is speaking.
type director struct {
	speaker string        // sid of a person
	shown   string        // sid of the track chosen last
	from    time.Duration // when it was
}

// listen decides who the speaker is, from since when people have been talking.
// It stays the same one while they talk, and in a silence. It says whether it
// is somebody else now.
func (d *director) listen(talking map[string]time.Duration, now time.Duration) bool {
	if _, still := talking[d.speaker]; still {
		return false
	}
	next, first := "", now-speakerFor
	for who, since := range talking {
		if since < first || since == first && (next == "" || who < next) {
			next, first = who, since
		}
	}
	if next == "" {
		return false
	}
	d.speaker = next
	return true
}

// choose returns the track to show, "" for none.
func (d *director) choose(cameras []camera, now time.Duration) string {
	rank := func(c camera) int {
		switch {
		case c.screen:
			return 3 + c.order
		case c.person == d.speaker:
			return 2
		case c.sid == d.shown:
			return 1
		}
		return 0
	}
	var best, current *camera
	for i, c := range cameras {
		if c.sid == d.shown {
			current = &cameras[i]
		}
		if best == nil || rank(c) > rank(*best) || rank(c) == rank(*best) && c.order < best.order {
			best = &cameras[i]
		}
	}
	switch {
	case best == nil:
		d.shown = ""
	case best.sid == d.shown:
	case current != nil && !current.screen && !best.screen && now-d.from < shotFor:
	default:
		d.shown, d.from = best.sid, now
	}
	return d.shown
}
