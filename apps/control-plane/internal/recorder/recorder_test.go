package recorder

import (
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"net/http/httptest"
	"net/url"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gorilla/websocket"
	"github.com/pion/webrtc/v4"
	"github.com/pion/webrtc/v4/pkg/media"
	"go.uber.org/zap"
	"google.golang.org/protobuf/encoding/protowire"
)

// room is LiveKit as far as the recorder sees it: Ayşe with a microphone and a
// camera is in it, and everybody who connects gets both.
type room struct {
	t      *testing.T
	server *httptest.Server
	url    *url.URL
	mu     sync.Mutex
	joins  int
	ws     *websocket.Conn
	asked  map[string]bool // track -> wanted, as the recorder said last
	refuse bool
	// playing gets something when a recorder is connected.
	playing chan struct{}
}

func newRoom(t *testing.T) *room {
	r := &room{t: t, asked: map[string]bool{}, playing: make(chan struct{}, 8)}
	r.server = httptest.NewServer(r)
	t.Cleanup(r.server.Close)
	r.url, _ = url.Parse(r.server.URL)
	return r
}

func ayse(cameraOff bool) []byte {
	p := bytesField(nil, 1, []byte("PA_ayse"))
	p = bytesField(p, 2, []byte("user-1:pc"))
	p = numberField(p, 3, 2)
	p = bytesField(p, 9, []byte("Ayşe"))
	p = bytesField(p, 4, numberField(numberField(bytesField(nil, 1, []byte("TR_mic")), 2, 0), 9, 2))
	camera := numberField(numberField(bytesField(nil, 1, []byte("TR_cam")), 2, 1), 9, 1)
	if cameraOff {
		camera = numberField(camera, 4, 1)
	}
	return bytesField(p, 4, camera)
}

func (r *room) send(b []byte) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if err := r.ws.WriteMessage(websocket.BinaryMessage, b); err != nil {
		r.t.Log(err)
	}
}

func (r *room) update(people ...[]byte) {
	var b []byte
	for _, p := range people {
		b = bytesField(b, 1, p)
	}
	r.send(bytesField(nil, 5, b))
}

func (r *room) ServeHTTP(w http.ResponseWriter, req *http.Request) {
	if r.refuse || req.URL.Path != "/rtc" || req.Header.Get("Authorization") != "Bearer token" {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	ws, err := (&websocket.Upgrader{}).Upgrade(w, req, nil)
	if err != nil {
		r.t.Error(err)
		return
	}
	defer ws.Close()
	r.mu.Lock()
	r.ws = ws
	r.joins++
	r.mu.Unlock()

	pc, err := webrtc.NewPeerConnection(webrtc.Configuration{})
	if err != nil {
		r.t.Error(err)
		return
	}
	defer pc.Close()
	sound, _ := webrtc.NewTrackLocalStaticSample(webrtc.RTPCodecCapability{MimeType: webrtc.MimeTypeOpus}, "TR_mic", "PA_ayse|camera")
	picture, _ := webrtc.NewTrackLocalStaticSample(webrtc.RTPCodecCapability{MimeType: webrtc.MimeTypeVP8}, "TR_cam", "PA_ayse|camera")
	for _, t := range []webrtc.TrackLocal{sound, picture} {
		if _, err := pc.AddTrack(t); err != nil {
			r.t.Error(err)
		}
	}
	pc.OnICECandidate(func(c *webrtc.ICECandidate) {
		if c != nil {
			data, _ := json.Marshal(c.ToJSON())
			r.send(bytesField(nil, 4, numberField(bytesField(nil, 1, data), 2, 1)))
		}
	})
	stop := make(chan struct{})
	defer close(stop)
	pc.OnConnectionStateChange(func(s webrtc.PeerConnectionState) {
		if s == webrtc.PeerConnectionStateConnected {
			r.playing <- struct{}{}
			go r.play(sound, picture, stop)
		}
	})

	self := bytesField(nil, 1, []byte("PA_recorder"))
	r.send(bytesField(nil, 1, bytesField(bytesField(nil, 2, self), 3, ayse(false))))
	offer, err := pc.CreateOffer(nil)
	if err != nil {
		r.t.Error(err)
	}
	if err := pc.SetLocalDescription(offer); err != nil {
		r.t.Error(err)
	}
	r.send(bytesField(nil, 3, numberField(bytesField(bytesField(nil, 1, []byte("offer")), 2, []byte(offer.SDP)), 3, 7)))
	for {
		_, b, err := ws.ReadMessage()
		if err != nil {
			return
		}
		_ = each(b, func(field protowire.Number, _ uint64, data []byte) error {
			switch field {
			case 2:
				var d description
				if err := d.parse(data); err != nil || d.id != 7 {
					r.t.Errorf("answer to offer %d, %v", d.id, err)
				}
				if err := pc.SetRemoteDescription(webrtc.SessionDescription{Type: webrtc.SDPTypeAnswer, SDP: d.sdp}); err != nil {
					r.t.Error(err)
				}
			case 3:
				var c trickle
				if err := c.parse(data); err != nil || c.target != 1 {
					r.t.Errorf("candidate for %d, %v", c.target, err)
				}
				_ = pc.AddICECandidate(c.candidate)
			case 7:
				var sid string
				wanted := true
				_ = each(data, func(field protowire.Number, number uint64, data []byte) error {
					if field == 1 {
						sid = string(data)
					} else if field == 3 {
						wanted = number == 0
					}
					return nil
				})
				r.mu.Lock()
				r.asked[sid] = wanted
				r.mu.Unlock()
			}
			return nil
		})
	}
}

// wait waits for the recorder to be connected, which takes a slow machine a while.
func (r *room) wait() {
	r.t.Helper()
	select {
	case <-r.playing:
	case <-time.After(10 * time.Second):
		r.t.Fatal("the recorder does not connect")
	}
}

// play sends a tone, and a picture that is a keyframe every time.
func (r *room) play(sound, picture *webrtc.TrackLocalStaticSample, stop chan struct{}) {
	packets := tone(r.t, 440, 1, 100)
	t := time.NewTicker(frameTime)
	defer t.Stop()
	for i := 0; ; i++ {
		select {
		case <-stop:
			return
		case <-t.C:
			_ = sound.WriteSample(media.Sample{Data: packets[i%len(packets)].Payload, Duration: frameTime})
			if i%2 == 0 {
				_ = picture.WriteSample(media.Sample{Data: camera640, Duration: 2 * frameTime})
			}
		}
	}
}

// camera640 is the start of a keyframe of 640 x 360, and then nothing a decoder would like.
var camera640 = append([]byte{0, 0, 0, 0x9d, 0x01, 0x2a, 0x80, 0x02, 0x68, 0x01}, make([]byte, 2000)...)

func (r *room) record(t *testing.T) (*Recording, string) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "x.webm")
	rec, err := Start(context.Background(), Options{
		LiveKitURL: r.url, Path: path, MaxLength: time.Hour, Full: func() bool { return false }, Log: zap.NewNop().Sugar(),
		Token: func() (string, error) { return "token", nil },
	})
	if err != nil {
		t.Fatal(err)
	}
	return rec, path
}

func (r *Recording) wait(t *testing.T) Result {
	t.Helper()
	select {
	case <-r.Done():
	case <-time.After(10 * time.Second):
		t.Fatal("the recording does not end")
	}
	return r.Result()
}

func TestARoomIsRecorded(t *testing.T) {
	r := newRoom(t)
	start := time.Now()
	rec, path := r.record(t)
	r.wait()
	time.Sleep(1500 * ms)
	r.update(ayse(true)) // the camera goes off
	time.Sleep(500 * ms)
	rec.Stop()
	most := time.Since(start) + 100*ms
	result := rec.wait(t)
	if result.End != EndStopped || result.Err != nil || result.Length < 1800*ms || result.Length > most {
		t.Fatalf("ended: %+v", result)
	}

	c := readWebM(t, path)
	camera, blanks := 0, 0
	var sound []*block
	for i, b := range c.blocks {
		switch {
		case b.track == audioTrack:
			sound = append(sound, &c.blocks[i])
		case b.data == string(camera640):
			camera++
		case b.data == string(blank):
			blanks++
		default:
			t.Errorf("a picture of %d bytes at %v", len(b.data), b.at)
		}
	}
	if camera < 20 || blanks != 2 || len(sound) < 90 {
		t.Errorf("%d pictures from the camera, %d times none, %d of sound", camera, blanks, len(sound))
	}
	if !slices.IsSortedFunc(c.blocks, func(a, b block) int { return int(a.at - b.at) }) {
		t.Error("the blocks are not in order")
	}
	if first, last := c.blocks[0], c.blocks[len(c.blocks)-1]; first.track != videoTrack || last.data == string(camera640) {
		t.Errorf("begins with track %d and ends with a picture that was turned off", first.track)
	}
	var told []string
	for _, m := range result.Moments {
		told = append(told, m.Kind+m.Who)
	}
	if want := []string{"none", "cameraAyşe", "none"}; !slices.Equal(told, want) {
		t.Errorf("tells of %v, want %v", told, want)
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if wanted, said := r.asked["TR_cam"]; !said || wanted {
		t.Error("a camera that is not shown is still sent")
	}
}

func TestTheMeetingEnds(t *testing.T) {
	r := newRoom(t)
	rec, _ := r.record(t)
	r.send(bytesField(nil, 8, numberField(nil, 2, reasonRoomDeleted)))
	if result := rec.wait(t); result.End != EndClosed || result.Err != nil {
		t.Fatalf("ended: %+v", result)
	}
}

func TestALostConnectionIsMadeAgain(t *testing.T) {
	r := newRoom(t)
	start := time.Now()
	rec, path := r.record(t)
	r.wait()
	time.Sleep(500 * ms)
	r.mu.Lock()
	r.ws.Close()
	r.mu.Unlock()
	lost := time.Since(start)
	r.wait()
	time.Sleep(500 * ms)
	rec.Stop()
	if result := rec.wait(t); result.End != EndStopped || result.Err != nil {
		t.Fatalf("ended: %+v", result)
	}
	r.mu.Lock()
	joins := r.joins
	r.mu.Unlock()
	late := 0
	for _, b := range readWebM(t, path).blocks {
		if b.data == string(camera640) && b.at > lost {
			late++
		}
	}
	if joins != 2 || late == 0 {
		t.Errorf("joined %d times, %d pictures afterwards", joins, late)
	}
}

func TestARoomThatLetsNobodyIn(t *testing.T) {
	r := newRoom(t)
	r.refuse = true
	path := filepath.Join(t.TempDir(), "x.webm")
	_, err := Start(context.Background(), Options{LiveKitURL: r.url, Path: path, Token: func() (string, error) { return "token", nil }})
	if err == nil || !strings.Contains(err.Error(), "401") {
		t.Fatalf("started: %v", err)
	}
}

// aRecording is one without a connection, to be run by hand.
func aRecording(t *testing.T) *Recording {
	t.Helper()
	m, err := newMixer()
	if err != nil {
		t.Fatal(err)
	}
	f, err := createWebM(filepath.Join(t.TempDir(), "x.webm"), 1280, 720, time.Now())
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { f.f.Close() })
	return &Recording{
		opts:    Options{MaxLength: time.Hour, Full: func() bool { return false }, Log: zap.NewNop().Sugar()},
		started: time.Now(), mixer: m, file: f, alone: -1, pictureAt: -blankEvery, done: make(chan struct{}),
	}
}

func TestWhenARecordingEndsByItself(t *testing.T) {
	r := aRecording(t)
	r.mixer.next = 3598 * sampleRate // an hour of silence takes long to encode
	r.step(time.Hour - tick)
	if r.end != "" {
		t.Fatalf("ended early: %s", r.end)
	}
	r.step(time.Hour)
	if r.end != EndLength {
		t.Fatalf("after an hour: %q", r.end)
	}

	r = aRecording(t)
	r.opts.Full = func() bool { return true }
	r.step(checkEvery)
	if r.end != EndDiskFull {
		t.Fatalf("on a full disk: %q", r.end)
	}

	r = aRecording(t)
	r.alone = 0
	r.step(emptyFor - tick)
	if r.end != "" {
		t.Fatalf("ended while somebody might come back: %s", r.end)
	}
	r.step(emptyFor)
	if r.end != EndEmpty {
		t.Fatalf("in an empty room: %q", r.end)
	}
}

// The server may still tell of somebody's voice right after they left.
func TestSomebodyIsHeardAfterLeaving(t *testing.T) {
	r := aRecording(t)
	r.calls = make(chan func(), 1)
	r.link = &link{join: joined{self: participant{sid: "PA_recorder"}}}
	r.people, r.talking = map[string]*person{}, map[string]time.Duration{}
	told := func(s signal) {
		r.told(r.link, s)
		(<-r.calls)()
	}
	speaks := []speaker{{participant: "PA_ayse", active: true}}
	told(signal{update: []participant{{sid: "PA_ayse", name: "Ayşe"}}, speakers: speaks})
	r.direct(r.now() + speakerFor)
	if !slices.Contains(r.result.Moments, Moment{Kind: "speaker", Who: "Ayşe"}) {
		t.Fatalf("does not tell who speaks: %+v", r.result.Moments)
	}
	told(signal{update: []participant{{sid: "PA_ayse", gone: true}}})
	r.director.speaker = "PA_fatma"
	told(signal{speakers: speaks})
	r.direct(r.now() + speakerFor)
	if len(r.talking) != 0 {
		t.Errorf("hears %v", r.talking)
	}
}

func TestAPanicEndsOnlyTheRecording(t *testing.T) {
	r := aRecording(t)
	r.calls = make(chan func(), 1)
	go r.run()
	r.do(func() { panic("a packet from hell") })
	if result := r.wait(t); result.End != EndFailed || result.Err == nil {
		t.Fatalf("%+v", result)
	}
}

func TestADiskThatFails(t *testing.T) {
	r := aRecording(t)
	r.file.f.Close()
	r.step(2 * maxClusterTime)
	if r.end != EndFailed || r.result.Err == nil {
		t.Fatalf("ended %q: %v", r.end, r.result.Err)
	}
	r.finish()
	if r.Result().End != EndFailed || !errors.Is(r.Result().Err, r.result.Err) {
		t.Fatalf("%+v", r.Result())
	}
}
