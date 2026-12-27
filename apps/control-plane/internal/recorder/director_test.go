package recorder

import (
	"testing"
	"time"
)

func TestTheSpeakerIsWhoTalksOn(t *testing.T) {
	var d director
	talk := map[string]time.Duration{"a": 0}
	step := func(at time.Duration, want string) {
		t.Helper()
		d.listen(talk, at)
		if d.speaker != want {
			t.Fatalf("at %v the speaker is %q, want %q", at, d.speaker, want)
		}
	}
	step(time.Second, "")
	step(1500*ms, "a")
	talk["b"] = 2 * time.Second // talks into it
	step(9*time.Second, "a")
	delete(talk, "a")
	step(9*time.Second, "b")
	delete(talk, "b")
	talk["a"] = 10 * time.Second // coughs
	step(11*time.Second, "b")
	delete(talk, "a")
	step(20*time.Second, "b")
}

func TestWhatIsShown(t *testing.T) {
	a, b := camera{sid: "cam-a", person: "a", order: 1}, camera{sid: "cam-b", person: "b", order: 2}
	screen, second := camera{sid: "screen", person: "a", screen: true, order: 3}, camera{sid: "second", person: "b", screen: true, order: 4}
	var d director
	step := func(at time.Duration, speaker, want string, cameras ...camera) {
		t.Helper()
		d.speaker = speaker
		if got := d.choose(cameras, at); got != want {
			t.Fatalf("at %v shows %q, want %q", at, got, want)
		}
	}
	step(0, "", "")
	step(0, "", "cam-a", a, b)
	step(time.Second, "b", "cam-a", a, b)   // not so soon
	step(4*time.Second, "b", "cam-b", a, b) // now
	step(9*time.Second, "c", "cam-b", a, b) // c has no camera
	step(10*time.Second, "a", "screen", a, b, screen)
	step(11*time.Second, "a", "second", a, b, screen, second)
	step(12*time.Second, "a", "screen", a, b, screen)
	step(12*time.Second, "b", "cam-b", a, b) // the screen is gone
	step(12500*ms, "b", "cam-a", a)          // the camera shown is turned off
	step(13*time.Second, "b", "", []camera{}...)
}
