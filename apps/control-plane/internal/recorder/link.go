package recorder

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"strings"
	"sync"
	"time"

	"github.com/gorilla/websocket"
	"github.com/pion/ice/v4"
	"github.com/pion/interceptor"
	"github.com/pion/rtcp"
	"github.com/pion/rtp"
	"github.com/pion/webrtc/v4"
)

const (
	dialTimeout  = 10 * time.Second
	writeTimeout = 5 * time.Second
	// silence is how long the server may say nothing: it answers every ping.
	silence      = 30 * time.Second
	pingInterval = 10 * time.Second
)

// listener is told what a link brings. Its methods are called from several
// goroutines.
type listener interface {
	told(l *link, s signal)
	track(l *link, sid string, video bool, ssrc uint32)
	packet(l *link, sid string, p *rtp.Packet)
	// lost is called once, unless the link was closed from this side.
	lost(l *link, err error)
}

// link is a connection to a room that only listens.
type link struct {
	ws   *websocket.Conn
	pc   *webrtc.PeerConnection
	to   listener
	join joined

	write sync.Mutex
	ended chan struct{}
	once  sync.Once
}

// connect joins a room with a token. After that, to is told what happens.
func connect(ctx context.Context, base *url.URL, token string, to listener) (*link, error) {
	ctx, cancel := context.WithTimeout(ctx, dialTimeout)
	defer cancel()

	at := *base
	at.Scheme = strings.Replace(at.Scheme, "http", "ws", 1)
	at.Path = strings.TrimRight(at.Path, "/") + "/rtc"
	at.RawQuery = url.Values{
		"protocol": {protocolVersion}, "sdk": {"go"}, "version": {"2.0.0"}, "auto_subscribe": {"1"},
	}.Encode()
	dialer := websocket.Dialer{HandshakeTimeout: dialTimeout}
	ws, res, err := dialer.DialContext(ctx, at.String(), http.Header{"Authorization": {"Bearer " + token}})
	if err != nil {
		if res != nil {
			err = fmt.Errorf("%w: %s", err, res.Status)
		}
		return nil, err
	}
	l := &link{ws: ws, to: to, ended: make(chan struct{})}
	_ = ws.SetReadDeadline(time.Now().Add(dialTimeout))
	s, err := l.read()
	if err == nil && s.join == nil {
		err = errors.New("the server did not let the recorder in")
	}
	if err == nil {
		l.join = *s.join
		l.pc, err = l.peer()
	}
	if err != nil {
		_ = ws.Close()
		return nil, err
	}
	return l, nil
}

// start begins to listen.
func (l *link) start() {
	go l.listen()
	go l.ping()
}

// peer prepares the connection that picture and sound come through.
func (l *link) peer() (*webrtc.PeerConnection, error) {
	media := &webrtc.MediaEngine{}
	feedback := []webrtc.RTCPFeedback{{Type: "ccm", Parameter: "fir"}, {Type: "nack"}, {Type: "nack", Parameter: "pli"}}
	for _, c := range []struct {
		kind  webrtc.RTPCodecType
		codec webrtc.RTPCodecParameters
	}{
		{webrtc.RTPCodecTypeAudio, webrtc.RTPCodecParameters{PayloadType: 111, RTPCodecCapability: webrtc.RTPCodecCapability{
			MimeType: webrtc.MimeTypeOpus, ClockRate: sampleRate, Channels: 2, SDPFmtpLine: "minptime=10;useinbandfec=1"}}},
		{webrtc.RTPCodecTypeVideo, webrtc.RTPCodecParameters{PayloadType: 96, RTPCodecCapability: webrtc.RTPCodecCapability{
			MimeType: webrtc.MimeTypeVP8, ClockRate: videoRate, RTCPFeedback: feedback}}},
		{webrtc.RTPCodecTypeVideo, webrtc.RTPCodecParameters{PayloadType: 97, RTPCodecCapability: webrtc.RTPCodecCapability{
			MimeType: webrtc.MimeTypeRTX, ClockRate: videoRate, SDPFmtpLine: "apt=96"}}},
	} {
		if err := media.RegisterCodec(c.codec, c.kind); err != nil {
			return nil, err
		}
	}
	interceptors := &interceptor.Registry{}
	if err := webrtc.RegisterDefaultInterceptors(media, interceptors); err != nil {
		return nil, err
	}
	var settings webrtc.SettingEngine
	settings.SetICEMulticastDNSMode(ice.MulticastDNSModeDisabled) // it knows the server's address
	pc, err := webrtc.NewAPI(webrtc.WithMediaEngine(media), webrtc.WithInterceptorRegistry(interceptors), webrtc.WithSettingEngine(settings)).
		NewPeerConnection(webrtc.Configuration{})
	if err != nil {
		return nil, err
	}
	pc.OnICECandidate(func(c *webrtc.ICECandidate) {
		if c == nil {
			return
		}
		if b, err := trickleRequest(c.ToJSON()); err == nil {
			l.send(b)
		}
	})
	pc.OnConnectionStateChange(func(state webrtc.PeerConnectionState) {
		if state == webrtc.PeerConnectionStateFailed {
			l.end(errors.New("the connection to the media server broke"))
		}
	})
	pc.OnTrack(func(t *webrtc.TrackRemote, r *webrtc.RTPReceiver) {
		go func() { // reports have to be read to be taken into account
			b := make([]byte, 1500)
			for {
				if _, _, err := r.Read(b); err != nil {
					return
				}
			}
		}()
		sid := t.ID()
		l.to.track(l, sid, t.Kind() == webrtc.RTPCodecTypeVideo, uint32(t.SSRC()))
		for {
			p, _, err := t.ReadRTP()
			if err != nil {
				return
			}
			l.to.packet(l, sid, p)
		}
	})
	return pc, nil
}

func (l *link) read() (signal, error) {
	for {
		kind, b, err := l.ws.ReadMessage()
		if err != nil {
			return signal{}, err
		}
		if kind == websocket.BinaryMessage {
			return parseSignal(b)
		}
	}
}

func (l *link) listen() {
	var early []webrtc.ICECandidateInit // came before the offer they belong to
	for {
		_ = l.ws.SetReadDeadline(time.Now().Add(silence))
		s, err := l.read()
		if err != nil {
			l.end(err)
			return
		}
		switch {
		case s.offer != nil:
			if err := l.answer(*s.offer); err != nil {
				l.end(err)
				return
			}
			for _, c := range early {
				_ = l.pc.AddICECandidate(c)
			}
			early = nil
		case s.trickle != nil:
			if s.trickle.target == 0 || s.trickle.candidate.Candidate == "" {
				break
			}
			if l.pc.RemoteDescription() == nil {
				early = append(early, s.trickle.candidate)
			} else {
				_ = l.pc.AddICECandidate(s.trickle.candidate) // others may work
			}
		default:
			l.to.told(l, s)
		}
	}
}

func (l *link) answer(offer description) error {
	if err := l.pc.SetRemoteDescription(webrtc.SessionDescription{Type: webrtc.SDPTypeOffer, SDP: offer.sdp}); err != nil {
		return err
	}
	answer, err := l.pc.CreateAnswer(nil)
	if err != nil {
		return err
	}
	if err := l.pc.SetLocalDescription(answer); err != nil {
		return err
	}
	l.send(answerRequest(answer.SDP, offer.id))
	return nil
}

func (l *link) ping() {
	every := pingInterval
	if l.join.pingInterval > 0 {
		every = min(every, l.join.pingInterval)
	}
	t := time.NewTicker(every)
	defer t.Stop()
	for {
		select {
		case <-l.ended:
			return
		case now := <-t.C:
			l.send(pingRequest(now))
		}
	}
}

// send writes a message. If that fails, reading fails as well, which ends the link.
func (l *link) send(b []byte) {
	l.write.Lock()
	defer l.write.Unlock()
	_ = l.ws.SetWriteDeadline(time.Now().Add(writeTimeout))
	if l.ws.WriteMessage(websocket.BinaryMessage, b) != nil {
		_ = l.ws.Close()
	}
}

// askKeyframe asks for a picture that needs none before it.
func (l *link) askKeyframe(ssrc uint32) {
	_ = l.pc.WriteRTCP([]rtcp.Packet{&rtcp.PictureLossIndication{MediaSSRC: ssrc}})
}

func (l *link) end(err error) {
	l.once.Do(func() {
		close(l.ended)
		l.to.lost(l, err)
		l.shut()
	})
}

// close leaves the room.
func (l *link) close() {
	l.once.Do(func() {
		close(l.ended)
		l.send(leaveRequest())
		l.shut()
	})
}

func (l *link) shut() {
	_ = l.ws.Close()
	_ = l.pc.Close()
}
