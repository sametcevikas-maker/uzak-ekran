package recorder

import (
	"bufio"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"math"
	"os"
	"time"
)

// Element IDs of the part of Matroska that WebM uses (RFC 9559).
const (
	idEBML        = 0x1A45DFA3
	idSegment     = 0x18538067
	idSeekHead    = 0x114D9B74
	idVoid        = 0xEC
	idInfo        = 0x1549A966
	idTracks      = 0x1654AE6B
	idCluster     = 0x1F43B675
	idTimestamp   = 0xE7
	idSimpleBlock = 0xA3
	idCues        = 0x1C53BB6B
)

const (
	videoTrack = 1
	audioTrack = 2

	flagKeyframe = 0x80

	// A cluster is written in one go, so a crash loses at most this much.
	maxClusterTime = 5 * time.Second
	maxClusterSize = 4 << 20
)

// element encodes one with a size of the usual, shortest length.
func element(id uint32, body ...[]byte) []byte {
	n := 0
	for _, b := range body {
		n += len(b)
	}
	out := appendID(nil, id)
	size := 1
	for size < 8 && uint64(n) >= 1<<(7*size)-1 {
		size++
	}
	out = appendSize(out, uint64(n), size)
	for _, b := range body {
		out = append(out, b...)
	}
	return out
}

func appendID(to []byte, id uint32) []byte {
	for shift := 24; shift >= 0; shift -= 8 {
		if b := byte(id >> shift); b != 0 || id>>shift != 0 {
			to = append(to, b)
		}
	}
	return to
}

func appendSize(to []byte, n uint64, length int) []byte {
	n |= 1 << (7 * length)
	for i := length - 1; i >= 0; i-- {
		to = append(to, byte(n>>(8*i)))
	}
	return to
}

func number(id uint32, v uint64) []byte {
	return element(id, binary.BigEndian.AppendUint64(nil, v))
}

func text(id uint32, s string) []byte { return element(id, []byte(s)) }

// unknownSize marks a Segment that is still being written.
const unknownSize = 1<<56 - 1

// The start of a file has the same length whether the file is finished or not,
// so that finishing one only fills it in.
const (
	seekHeadRoom = 96
	durationRoom = 11 // ID, size and a float64
)

// layout is where in a file things are.
type layout struct {
	segment  int64 // the first byte inside the Segment: positions count from here
	seekHead int64
	info     int64
	duration int64
	tracks   int64
	clusters int64
}

// header returns what a file starts with. The picture's size is a hint for
// players: VP8's keyframes carry their own, and it changes with who is shown.
func header(width, height int, start time.Time) ([]byte, layout) {
	var at layout
	b := element(idEBML,
		number(0x4286, 1), number(0x42F7, 1), number(0x42F2, 4), number(0x42F3, 8), // versions and lengths
		text(0x4282, "webm"), number(0x4287, 4), number(0x4285, 2))
	b = appendSize(appendID(b, idSegment), unknownSize, 8)
	at.segment = int64(len(b))

	at.seekHead = int64(len(b))
	b = append(b, void(seekHeadRoom)...)

	at.info = int64(len(b))
	info := number(0x2AD7B1, uint64(time.Millisecond)) // TimestampScale
	since2001 := start.Sub(time.Date(2001, 1, 1, 0, 0, 0, 0, time.UTC))
	info = append(info, number(0x4461, uint64(since2001.Nanoseconds()))...) // DateUTC
	info = append(info, text(0x4D80, "Uzak Ekran")...)                      // MuxingApp
	info = append(info, text(0x5741, "Uzak Ekran")...)                      // WritingApp
	info = append(info, void(durationRoom)...)
	infoElement := element(idInfo, info)
	b = append(b, infoElement...)
	at.duration = int64(len(b)) - durationRoom

	at.tracks = int64(len(b))
	b = append(b, element(idTracks,
		element(0xAE, number(0xD7, videoTrack), number(0x73C5, videoTrack), number(0x83, 1), number(0x9C, 0),
			text(0x86, "V_VP8"), element(0xE0, number(0xB0, uint64(width)), number(0xBA, uint64(height)))),
		element(0xAE, number(0xD7, audioTrack), number(0x73C5, audioTrack), number(0x83, 2), number(0x9C, 0),
			text(0x86, "A_OPUS"), element(0x63A2, opusHead()),
			number(0x56AA, uint64(encoderDelay)*uint64(time.Second)/sampleRate), number(0x56BB, uint64(80*time.Millisecond)),
			element(0xE1, element(0xB5, binary.BigEndian.AppendUint64(nil, math.Float64bits(sampleRate))), number(0x9F, 1))),
	)...)
	at.clusters = int64(len(b))
	return b, at
}

// opusHead is how a decoder is set up (RFC 7845, 5.1).
func opusHead() []byte {
	b := append([]byte("OpusHead"), 1, 1) // version, channels
	b = binary.LittleEndian.AppendUint16(b, encoderDelay)
	b = binary.LittleEndian.AppendUint32(b, sampleRate)
	return append(b, 0, 0, 0) // gain, channel mapping
}

// void returns an element of n bytes, up to 128, that says nothing.
func void(n int) []byte {
	b := make([]byte, n)
	b[0], b[1] = idVoid, 0x80|byte(n-2)
	return b
}

// cue is where a player can start.
type cue struct {
	at      time.Duration
	cluster int64 // position in the Segment
}

// webm writes a WebM file with a VP8 and an Opus track. What it has written can
// be made into a proper file at any time, also after a crash: see finish.
type webm struct {
	f       *os.File
	layout  layout
	size    int64
	cues    []cue
	last    time.Duration // the latest block
	block   []byte        // the cluster being put together
	started time.Duration // its time
	key     bool          // its first block of picture is a keyframe
}

func createWebM(path string, width, height int, start time.Time) (*webm, error) {
	f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_RDWR, 0o600)
	if err != nil {
		return nil, err
	}
	b, at := header(width, height, start)
	if _, err := f.Write(b); err != nil {
		return nil, errors.Join(err, f.Close())
	}
	return &webm{f: f, layout: at, size: int64(len(b))}, nil
}

// write adds a frame. They have to come in the order of their times.
func (w *webm) write(track byte, at time.Duration, key bool, data []byte) error {
	at = at.Truncate(time.Millisecond)
	picture := key && track == videoTrack
	if len(w.block) > 0 && (picture || at-w.started >= maxClusterTime || len(w.block) >= maxClusterSize) {
		if err := w.flush(); err != nil {
			return err
		}
	}
	if len(w.block) == 0 {
		w.started, w.key = at, picture
		w.block = append(w.block, number(idTimestamp, uint64(at/time.Millisecond))...)
	}
	w.last = max(w.last, at)

	w.block = appendID(w.block, idSimpleBlock)
	w.block = appendSize(w.block, uint64(len(data)+4), 4)
	w.block = append(w.block, 0x80|track)
	w.block = binary.BigEndian.AppendUint16(w.block, uint16(int16((at-w.started)/time.Millisecond)))
	flags := byte(0)
	if key {
		flags = flagKeyframe
	}
	w.block = append(append(w.block, flags), data...)
	return nil
}

// flush writes the cluster to the file.
func (w *webm) flush() error {
	if len(w.block) == 0 {
		return nil
	}
	b := appendSize(appendID(nil, idCluster), uint64(len(w.block)), 8)
	if _, err := w.f.Write(append(b, w.block...)); err != nil {
		return err
	}
	if w.key {
		w.cues = append(w.cues, cue{at: w.started, cluster: w.size - w.layout.segment})
	}
	w.size += int64(len(b) + len(w.block))
	w.block = w.block[:0]
	return nil
}

// close finishes the file.
func (w *webm) close() (time.Duration, error) {
	err := w.flush()
	if err == nil {
		err = seal(w.f, w.layout, w.size, w.cues, w.last)
	}
	return w.last, errors.Join(err, w.f.Close())
}

// seal fills in what is only known at the end: how long the file is and where
// to start playing in the middle.
func seal(f *os.File, at layout, size int64, cues []cue, last time.Duration) error {
	var points []byte
	for _, c := range cues {
		points = append(points, element(0xBB, number(0xB3, uint64(c.at/time.Millisecond)),
			element(0xB7, number(0xF7, videoTrack), number(0xF1, uint64(c.cluster))))...)
	}
	end := size
	if len(points) > 0 {
		b := element(idCues, points)
		if _, err := f.WriteAt(b, size); err != nil {
			return err
		}
		end += int64(len(b))
	}
	if err := f.Truncate(end); err != nil {
		return err
	}

	seek := func(id uint32, position int64) []byte {
		return element(0x4DBB, element(0x53AB, appendID(nil, id)), number(0x53AC, uint64(position-at.segment)))
	}
	entries := append(seek(idInfo, at.info), seek(idTracks, at.tracks)...)
	if len(points) > 0 {
		entries = append(entries, seek(idCues, size)...)
	}
	head := element(idSeekHead, entries)
	head = append(head, void(seekHeadRoom-len(head))...)
	duration := element(0x4489, binary.BigEndian.AppendUint64(nil, math.Float64bits(float64(last/time.Millisecond)+frameTime.Seconds()*1000)))
	for _, patch := range []struct {
		at int64
		b  []byte
	}{
		{at.seekHead, head},
		{at.duration, duration},
		{at.segment - 8, appendSize(nil, uint64(end-at.segment), 8)},
	} {
		if _, err := f.WriteAt(patch.b, patch.at); err != nil {
			return err
		}
	}
	return f.Sync()
}

var errNoVideo = errors.New("nothing was recorded")

// Finish makes a proper file of one that was cut off: the program was stopped
// in the middle of a recording. It returns how long the recording is.
func Finish(path string) (time.Duration, error) {
	f, err := os.OpenFile(path, os.O_RDWR, 0)
	if err != nil {
		return 0, err
	}
	defer f.Close()
	r := bufio.NewReaderSize(f, 1<<20)
	at, err := readLayout(r)
	if err != nil {
		return 0, fmt.Errorf("%s: %w", path, err)
	}
	size, last := at.clusters, time.Duration(0)
	var cues []cue
	for {
		id, length, n, err := readHeader(r)
		if err != nil || id != idCluster || length > 4*maxClusterSize {
			break // cut off here, or the cues of a file that was finished before
		}
		body := make([]byte, length)
		if _, err := io.ReadFull(r, body); err != nil {
			break
		}
		start, end, key, ok := readCluster(body)
		if !ok {
			break
		}
		if key {
			cues = append(cues, cue{at: start, cluster: size - at.segment})
		}
		last = max(last, end)
		size += int64(n) + int64(length)
	}
	if size == at.clusters {
		return 0, errNoVideo
	}
	return last, seal(f, at, size, cues, last)
}

type byteReader interface {
	io.Reader
	io.ByteReader
}

// readHeader reads an element's ID and size, and says how many bytes they took.
func readHeader(r byteReader) (id uint32, size uint64, n int, err error) {
	first, err := r.ReadByte()
	if err != nil {
		return 0, 0, 0, err
	}
	idLength := leading(first)
	if idLength > 4 {
		return 0, 0, 0, errors.New("not an element")
	}
	id = uint32(first)
	for range idLength - 1 {
		b, err := r.ReadByte()
		if err != nil {
			return 0, 0, 0, err
		}
		id = id<<8 | uint32(b)
	}
	if first, err = r.ReadByte(); err != nil {
		return 0, 0, 0, err
	}
	sizeLength := leading(first)
	if sizeLength > 8 {
		return 0, 0, 0, errors.New("not a size")
	}
	size = uint64(first) &^ (1 << (8 - sizeLength))
	for range sizeLength - 1 {
		b, err := r.ReadByte()
		if err != nil {
			return 0, 0, 0, err
		}
		size = size<<8 | uint64(b)
	}
	return id, size, idLength + sizeLength, nil
}

// leading is the length that a first byte announces: 1 for 1xxxxxxx to 8 for 00000001.
func leading(b byte) int {
	n := 1
	for n <= 8 && b&(0x80>>(n-1)) == 0 {
		n++
	}
	return n
}

// readLayout reads the start of a file that header made.
func readLayout(r byteReader) (layout, error) {
	bad := errors.New("not a recording")
	var at layout
	skip := func(want uint32, from int64) (int64, error) {
		id, size, n, err := readHeader(r)
		if err != nil {
			return 0, err
		}
		if id != want || size > 1<<16 {
			return 0, bad
		}
		_, err = io.CopyN(io.Discard, r, int64(size))
		return from + int64(n) + int64(size), err
	}
	pos, err := skip(idEBML, 0)
	if err != nil {
		return at, err
	}
	id, _, n, err := readHeader(r)
	if err != nil || id != idSegment {
		return at, errors.Join(bad, err)
	}
	at.segment = pos + int64(n)
	at.seekHead, at.info = at.segment, at.segment+seekHeadRoom
	// The room at the front: empty, or what an earlier finish put there.
	if _, err := io.CopyN(io.Discard, r, seekHeadRoom); err != nil {
		return at, err
	}
	if at.tracks, err = skip(idInfo, at.info); err != nil {
		return at, err
	}
	at.duration = at.tracks - durationRoom
	at.clusters, err = skip(idTracks, at.tracks)
	return at, err
}

// readCluster returns the times a cluster is from and to, and whether its
// first picture is a keyframe that starts it.
func readCluster(b []byte) (start, end time.Duration, key, ok bool) {
	r := &sliceReader{b: b}
	id, size, _, err := readHeader(r)
	if err != nil || id != idTimestamp || size != 8 || len(r.b) < 8 {
		return 0, 0, false, false
	}
	start = time.Duration(binary.BigEndian.Uint64(r.b)) * time.Millisecond
	end, r.b = start, r.b[8:]
	for first := true; len(r.b) > 0; first = false {
		id, size, _, err := readHeader(r)
		if err != nil || id != idSimpleBlock || size < 4 || uint64(len(r.b)) < size {
			return 0, 0, false, false
		}
		end = max(end, start+time.Duration(int16(binary.BigEndian.Uint16(r.b[1:])))*time.Millisecond)
		if first {
			key = r.b[0] == 0x80|videoTrack && r.b[3]&flagKeyframe != 0
		}
		r.b = r.b[size:]
	}
	return start, end, key, true
}

type sliceReader struct{ b []byte }

func (s *sliceReader) ReadByte() (byte, error) {
	if len(s.b) == 0 {
		return 0, io.EOF
	}
	b := s.b[0]
	s.b = s.b[1:]
	return b, nil
}

func (s *sliceReader) Read(p []byte) (int, error) {
	if len(s.b) == 0 {
		return 0, io.EOF
	}
	n := copy(p, s.b)
	s.b = s.b[n:]
	return n, nil
}
