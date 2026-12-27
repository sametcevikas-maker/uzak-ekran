package recorder

import (
	"encoding/json"
	"errors"
	"math"
	"time"

	"github.com/pion/webrtc/v4"
	"google.golang.org/protobuf/encoding/protowire"
)

// The part of LiveKit's signaling (livekit_rtc.proto, livekit_models.proto)
// that a listener needs, read and written field by field: LiveKit's own Go
// packages would bring some hundred others along.

const protocolVersion = "15"

// sourceScreenShare is a track that shows a screen (TrackSource).
const sourceScreenShare = 3

// Reasons for a goodbye (DisconnectReason) after which there is nothing to
// come back to.
const (
	reasonDuplicate   = 2
	reasonRemoved     = 4
	reasonRoomDeleted = 5
	reasonRoomClosed  = 10
)

// signal is a message from the server; what it is not about is nil.
type signal struct {
	join     *joined
	offer    *description
	trickle  *trickle
	update   []participant
	speakers []speaker
	leave    *leave
}

type joined struct {
	self         participant
	others       []participant
	pingInterval time.Duration
}

type participant struct {
	sid, identity, name string
	gone                bool
	tracks              []trackInfo
}

type trackInfo struct {
	sid, name string
	video     bool
	muted     bool
	source    uint64
}

type speaker struct {
	participant string // its sid
	level       float32
	active      bool
}

type description struct {
	kind, sdp string
	id        uint64
}

type trickle struct {
	candidate webrtc.ICECandidateInit
	target    uint64 // 0: the connection to publish with, 1: the one to listen with
}

type leave struct{ reason uint64 }

// final tells that the meeting is over for this listener.
func (l leave) final() bool {
	switch l.reason {
	case reasonDuplicate, reasonRemoved, reasonRoomDeleted, reasonRoomClosed:
		return true
	}
	return false
}

var errWire = errors.New("not a message of LiveKit's")

// each visits a message's fields: number is the value of a numeric one, data
// what another holds.
func each(b []byte, visit func(field protowire.Number, number uint64, data []byte) error) error {
	for len(b) > 0 {
		field, kind, n := protowire.ConsumeTag(b)
		if n < 0 {
			return errWire
		}
		b = b[n:]
		var number uint64
		var data []byte
		switch kind {
		case protowire.VarintType:
			number, n = protowire.ConsumeVarint(b)
		case protowire.Fixed32Type:
			var v uint32
			v, n = protowire.ConsumeFixed32(b)
			number = uint64(v)
		case protowire.Fixed64Type:
			number, n = protowire.ConsumeFixed64(b)
		case protowire.BytesType:
			data, n = protowire.ConsumeBytes(b)
		default:
			n = protowire.ConsumeFieldValue(field, kind, b)
		}
		if n < 0 {
			return errWire
		}
		b = b[n:]
		if err := visit(field, number, data); err != nil {
			return err
		}
	}
	return nil
}

func parseSignal(b []byte) (signal, error) {
	var s signal
	err := each(b, func(field protowire.Number, _ uint64, data []byte) error {
		var err error
		switch field {
		case 1:
			s.join = &joined{}
			err = s.join.parse(data)
		case 3:
			s.offer = &description{}
			err = s.offer.parse(data)
		case 4:
			s.trickle = &trickle{}
			err = s.trickle.parse(data)
		case 5:
			err = each(data, func(field protowire.Number, _ uint64, data []byte) error {
				if field != 1 {
					return nil
				}
				p, err := parseParticipant(data)
				s.update = append(s.update, p)
				return err
			})
		case 8:
			s.leave = &leave{}
			err = each(data, func(field protowire.Number, number uint64, _ []byte) error {
				if field == 2 {
					s.leave.reason = number
				}
				return nil
			})
		case 10:
			err = each(data, func(field protowire.Number, _ uint64, data []byte) error {
				if field != 1 {
					return nil
				}
				var who speaker
				err := each(data, func(field protowire.Number, number uint64, data []byte) error {
					switch field {
					case 1:
						who.participant = string(data)
					case 2:
						who.level = math.Float32frombits(uint32(number))
					case 3:
						who.active = number != 0
					}
					return nil
				})
				s.speakers = append(s.speakers, who)
				return err
			})
		}
		return err
	})
	return s, err
}

func (j *joined) parse(b []byte) error {
	return each(b, func(field protowire.Number, number uint64, data []byte) (err error) {
		switch field {
		case 2:
			j.self, err = parseParticipant(data)
		case 3:
			var p participant
			p, err = parseParticipant(data)
			j.others = append(j.others, p)
		case 11:
			j.pingInterval = time.Duration(number) * time.Second
		}
		return err
	})
}

func parseParticipant(b []byte) (participant, error) {
	const disconnected = 3
	var p participant
	err := each(b, func(field protowire.Number, number uint64, data []byte) error {
		switch field {
		case 1:
			p.sid = string(data)
		case 2:
			p.identity = string(data)
		case 3:
			p.gone = number == disconnected
		case 4:
			var t trackInfo
			err := each(data, func(field protowire.Number, number uint64, data []byte) error {
				switch field {
				case 1:
					t.sid = string(data)
				case 2:
					t.video = number == 1
				case 3:
					t.name = string(data)
				case 4:
					t.muted = number != 0
				case 9:
					t.source = number
				}
				return nil
			})
			p.tracks = append(p.tracks, t)
			return err
		case 9:
			p.name = string(data)
		}
		return nil
	})
	return p, err
}

func (d *description) parse(b []byte) error {
	return each(b, func(field protowire.Number, number uint64, data []byte) error {
		switch field {
		case 1:
			d.kind = string(data)
		case 2:
			d.sdp = string(data)
		case 3:
			d.id = number
		}
		return nil
	})
}

func (t *trickle) parse(b []byte) error {
	return each(b, func(field protowire.Number, number uint64, data []byte) error {
		switch field {
		case 1:
			return json.Unmarshal(data, &t.candidate) // left out in the one that says "no more"
		case 2:
			t.target = number
		}
		return nil
	})
}

// What a listener sends: each is a whole message.

func bytesField(to []byte, field protowire.Number, data []byte) []byte {
	return protowire.AppendBytes(protowire.AppendTag(to, field, protowire.BytesType), data)
}

func numberField(to []byte, field protowire.Number, v uint64) []byte {
	return protowire.AppendVarint(protowire.AppendTag(to, field, protowire.VarintType), v)
}

func answerRequest(sdp string, id uint64) []byte {
	b := bytesField(nil, 1, []byte("answer"))
	b = bytesField(b, 2, []byte(sdp))
	return bytesField(nil, 2, numberField(b, 3, id))
}

func trickleRequest(c webrtc.ICECandidateInit) ([]byte, error) {
	data, err := json.Marshal(c)
	if err != nil {
		return nil, err
	}
	const subscriber = 1
	return bytesField(nil, 3, numberField(bytesField(nil, 1, data), 2, subscriber)), nil
}

// trackRequest asks for a picture in the best quality, or not to be sent one.
func trackRequest(sid string, wanted bool) []byte {
	const high = 2
	b := bytesField(nil, 1, []byte(sid))
	if wanted {
		b = numberField(b, 4, high)
	} else {
		b = numberField(b, 3, 1)
	}
	return bytesField(nil, 7, b)
}

func leaveRequest() []byte { return bytesField(nil, 8, nil) }

func pingRequest(now time.Time) []byte {
	return bytesField(nil, 16, numberField(nil, 1, uint64(now.UnixMilli())))
}
