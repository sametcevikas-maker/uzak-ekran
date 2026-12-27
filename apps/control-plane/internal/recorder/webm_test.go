package recorder

import (
	"bufio"
	"bytes"
	"encoding/binary"
	"errors"
	"io"
	"math"
	"os"
	"path/filepath"
	"testing"
	"time"
)

type block struct {
	track byte
	at    time.Duration
	key   bool
	data  string
}

// contents is what a player finds in a file.
type contents struct {
	length   time.Duration
	blocks   []block
	cues     []cue
	clusters map[int64]time.Duration // position in the Segment -> time
}

// children splits an element's body into its children.
func children(t *testing.T, b []byte, visit func(id uint32, at int64, body []byte)) {
	t.Helper()
	r := &sliceReader{b: b}
	for len(r.b) > 0 {
		at := int64(len(b) - len(r.b))
		id, size, _, err := readHeader(r)
		if err != nil || size > uint64(len(r.b)) {
			t.Fatalf("at %d of %d: element %x with size %d: %v", at, len(b), id, size, err)
		}
		visit(id, at, r.b[:size])
		r.b = r.b[size:]
	}
}

func value(b []byte) (v uint64) {
	for _, x := range b {
		v = v<<8 | uint64(x)
	}
	return v
}

func readWebM(t *testing.T, path string) contents {
	t.Helper()
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	c := contents{clusters: map[int64]time.Duration{}}
	seeks := map[uint32]int64{}
	found := map[uint32]int64{}
	children(t, b, func(id uint32, _ int64, segment []byte) {
		if id != idSegment {
			return
		}
		children(t, segment, func(id uint32, at int64, body []byte) {
			found[id] = at
			switch id {
			case idSeekHead:
				children(t, body, func(_ uint32, _ int64, seek []byte) {
					var to uint32
					children(t, seek, func(id uint32, _ int64, body []byte) {
						if id == 0x53AB {
							to = uint32(value(body))
						} else {
							seeks[to] = int64(value(body))
						}
					})
				})
			case idInfo:
				children(t, body, func(id uint32, _ int64, body []byte) {
					if id == 0x4489 {
						c.length = time.Duration(math.Float64frombits(binary.BigEndian.Uint64(body))) * time.Millisecond
					}
				})
			case idCluster:
				var start time.Duration
				children(t, body, func(id uint32, _ int64, body []byte) {
					if id == idTimestamp {
						start = time.Duration(value(body)) * time.Millisecond
						c.clusters[at] = start
						return
					}
					c.blocks = append(c.blocks, block{
						body[0] & 0x7f, start + time.Duration(int16(value(body[1:3])))*time.Millisecond, body[3]&flagKeyframe != 0, string(body[4:]),
					})
				})
			case idCues:
				children(t, body, func(_ uint32, _ int64, point []byte) {
					var p cue
					children(t, point, func(id uint32, _ int64, body []byte) {
						if id == 0xB3 {
							p.at = time.Duration(value(body)) * time.Millisecond
							return
						}
						children(t, body, func(id uint32, _ int64, body []byte) {
							if id == 0xF1 {
								p.cluster = int64(value(body))
							}
						})
					})
					c.cues = append(c.cues, p)
				})
			}
		})
	})
	for id, at := range seeks {
		if found[id] != at {
			t.Errorf("the index says that element %x is at %d; it is at %d", id, at, found[id])
		}
	}
	if len(seeks) < 2 {
		t.Errorf("the index has %d entries", len(seeks))
	}
	return c
}

// write makes a file with 10 pictures a second, a keyframe every 2 seconds, and sound.
func write(t *testing.T, length time.Duration) (*webm, string, []block) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "x.webm")
	w, err := createWebM(path, 1280, 720, time.Now())
	if err != nil {
		t.Fatal(err)
	}
	var blocks []block
	for at := time.Duration(0); at < length; at += 20 * time.Millisecond {
		if at%(100*time.Millisecond) == 0 {
			blocks = append(blocks, block{videoTrack, at, at%(2*time.Second) == 0, "picture " + at.String()})
		}
		blocks = append(blocks, block{audioTrack, at, true, "sound " + at.String()})
	}
	for _, b := range blocks {
		if err := w.write(b.track, b.at, b.key, []byte(b.data)); err != nil {
			t.Fatal(err)
		}
	}
	return w, path, blocks
}

func same(t *testing.T, got, want []block) {
	t.Helper()
	if len(got) != len(want) {
		t.Fatalf("%d blocks, want %d", len(got), len(want))
	}
	for i := range got {
		if got[i] != want[i] {
			t.Fatalf("block %d is %+v, want %+v", i, got[i], want[i])
		}
	}
}

func checkCues(t *testing.T, c contents, want int) {
	t.Helper()
	if len(c.cues) != want {
		t.Fatalf("%d places to jump to, want %d", len(c.cues), want)
	}
	for i, p := range c.cues {
		if at, ok := c.clusters[p.cluster]; !ok || at != p.at || p.at != time.Duration(i)*2*time.Second {
			t.Errorf("place %d is at %v and points to the cluster of %v (%v)", i, p.at, at, ok)
		}
	}
}

func TestAFileHoldsWhatWasWritten(t *testing.T) {
	w, path, want := write(t, 9*time.Second)
	length, err := w.close()
	if err != nil || length != 8980*time.Millisecond {
		t.Fatalf("length %v, %v", length, err)
	}
	c := readWebM(t, path)
	same(t, c.blocks, want)
	checkCues(t, c, 5)
	if c.length != 9*time.Second {
		t.Errorf("the file says it is %v long", c.length)
	}
}

func TestAFileCutOffAnywhereIsSaved(t *testing.T) {
	w, path, all := write(t, 9*time.Second)
	if err := w.flush(); err != nil { // the last cluster is there, the rest is not
		t.Fatal(err)
	}
	whole, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	for size := len(whole); size > 0; size -= 997 {
		cut := filepath.Join(t.TempDir(), "cut.webm")
		if err := os.WriteFile(cut, whole[:size], 0o600); err != nil {
			t.Fatal(err)
		}
		length, err := Finish(cut)
		if err != nil {
			if int64(size) > w.layout.clusters+20_000 {
				t.Fatalf("cut to %d of %d bytes: %v", size, len(whole), err)
			}
			continue
		}
		c := readWebM(t, cut)
		same(t, c.blocks, all[:len(c.blocks)])
		if last := c.blocks[len(c.blocks)-1].at; last != length || size == len(whole) && len(c.blocks) != len(all) {
			t.Fatalf("cut to %d of %d bytes: %v long, the last block of %d at %v", size, len(whole), length, len(c.blocks), last)
		}
		checkCues(t, c, int(length/(2*time.Second))+1)

		// Once more changes nothing.
		before, _ := os.ReadFile(cut)
		if again, err := Finish(cut); err != nil || again != length {
			t.Fatalf("finished again: %v, %v", again, err)
		}
		if after, _ := os.ReadFile(cut); !bytes.Equal(before, after) {
			t.Fatal("finishing again changed the file")
		}
	}
}

func TestFinishRefusesOtherFiles(t *testing.T) {
	path := filepath.Join(t.TempDir(), "x.webm")
	for _, b := range [][]byte{nil, []byte("no video at all"), bytes.Repeat([]byte{0}, 500), element(idEBML, text(0x4282, "webm"))} {
		if err := os.WriteFile(path, b, 0o600); err != nil {
			t.Fatal(err)
		}
		if _, err := Finish(path); err == nil {
			t.Errorf("%q was taken for a recording", b)
		}
		if after, _ := os.ReadFile(path); !bytes.Equal(after, b) {
			t.Errorf("%q was changed", b)
		}
	}
	w, path, _ := write(t, 0)
	if _, err := Finish(path); !errors.Is(err, errNoVideo) {
		t.Errorf("a file without a picture: %v", err)
	}
	w.f.Close()
}

func TestSizes(t *testing.T) {
	for _, n := range []int{0, 1, 126, 127, 128, 16382, 16383, 16384, 2097150, 2097151} {
		b := element(idCues, make([]byte, n))
		r := bufio.NewReader(bytes.NewReader(b))
		id, size, header, err := readHeader(r)
		rest, _ := io.ReadAll(r)
		if err != nil || id != idCues || size != uint64(n) || len(rest) != n || header+n != len(b) {
			t.Errorf("%d bytes: read %x with %d and %d left, %v", n, id, size, len(rest), err)
		}
	}
}

// TestTheCutOffFile checks the file that the tests of the meetings start from.
func TestTheCutOffFile(t *testing.T) {
	w, path, _ := write(t, 3*time.Second)
	defer w.f.Close()
	if len(w.block) == 0 { // the last cluster is lost
		t.Fatal("nothing is lost")
	}
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	const kept = "testdata/cut.webm"
	if os.Getenv("UPDATE") != "" {
		if err := errors.Join(os.MkdirAll("testdata", 0o755), os.WriteFile(kept, b, 0o644)); err != nil {
			t.Fatal(err)
		}
	}
	want, err := os.ReadFile(kept)
	if err != nil || len(b) != len(want) {
		t.Fatalf("%s is out of date (%v): run this test with UPDATE=1", kept, err)
	}
}
