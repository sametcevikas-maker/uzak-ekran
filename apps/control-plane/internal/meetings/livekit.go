package meetings

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strings"
	"time"

	"github.com/golang-jwt/jwt/v5"
)

// Topics of what goes to everybody in a room next to picture and sound. The
// panel believes a chat message only when it comes from the server.
const chatTopic = "chat"

// Participant attributes; only the server may set them.
const handAttribute = "hand"

// minSecretLength is what LiveKit asks of a secret.
const minSecretLength = 32

// livekit talks to the media server: its RoomService (JSON over HTTP) and the
// tokens it takes. That is all its SDK would be used for here.
type livekit struct {
	base        *url.URL
	key, secret string
	http        *http.Client
}

func newLiveKit(base, key, secret string) (*livekit, error) {
	u, err := url.Parse(strings.TrimRight(base, "/"))
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Host == "" {
		return nil, fmt.Errorf("meetings.livekit_url / UZEK_LIVEKIT_URL: %q is not an http address", base)
	}
	if key == "" {
		return nil, errors.New("meetings.key / UZEK_LIVEKIT_KEY is empty")
	}
	if len(secret) < minSecretLength {
		return nil, fmt.Errorf("meetings.secret / UZEK_LIVEKIT_SECRET must be at least %d characters (openssl rand -hex 32)", minSecretLength)
	}
	return &livekit{base: u, key: key, secret: secret, http: &http.Client{Timeout: 5 * time.Second}}, nil
}

// grant is what a token allows. A person's token allows neither administering
// rooms nor changing the own name and attributes.
type grant struct {
	Room       string `json:"room,omitempty"`
	RoomJoin   bool   `json:"roomJoin,omitempty"`
	RoomList   bool   `json:"roomList,omitempty"`
	RoomCreate bool   `json:"roomCreate,omitempty"`
	RoomAdmin  bool   `json:"roomAdmin,omitempty"`

	// For the recorder, which only listens and which nobody sees. nil is "yes".
	CanPublish     *bool `json:"canPublish,omitempty"`
	CanPublishData *bool `json:"canPublishData,omitempty"`
	Hidden         bool  `json:"hidden,omitempty"`
	Recorder       bool  `json:"recorder,omitempty"`
}

type tokenClaims struct {
	jwt.RegisteredClaims
	Name     string `json:"name,omitempty"`
	Metadata string `json:"metadata,omitempty"`
	Video    grant  `json:"video"`
}

func (l *livekit) sign(c tokenClaims, identity string, ttl time.Duration, now time.Time) (string, error) {
	c.RegisteredClaims = jwt.RegisteredClaims{
		Issuer:  l.key,
		Subject: identity,
		// The clocks of the two containers may differ a little.
		NotBefore: jwt.NewNumericDate(now.Add(-30 * time.Second)),
		ExpiresAt: jwt.NewNumericDate(now.Add(ttl)),
	}
	return jwt.NewWithClaims(jwt.SigningMethodHS256, c).SignedString([]byte(l.secret))
}

// recorderToken lets the recorder of a recording into a room.
func (l *livekit) recorderToken(room, recording string, now time.Time) (string, error) {
	no := false
	return l.sign(tokenClaims{Video: grant{
		Room: room, RoomJoin: true, CanPublish: &no, CanPublishData: &no, Hidden: true, Recorder: true,
	}}, identity(recorderName, recording), joinTTL, now)
}

// check reads a token a browser brought. LiveKit renews tokens itself while
// somebody is connected, signed with the same secret, so this takes those too.
func (l *livekit) check(token string) (room, identity string, err error) {
	var c tokenClaims
	if _, err := jwt.ParseWithClaims(token, &c, func(*jwt.Token) (any, error) { return []byte(l.secret), nil },
		jwt.WithValidMethods([]string{jwt.SigningMethodHS256.Alg()}),
		jwt.WithIssuer(l.key), jwt.WithExpirationRequired(), jwt.WithLeeway(30*time.Second)); err != nil {
		return "", "", err
	}
	if !c.Video.RoomJoin || c.Video.Room == "" || c.Subject == "" {
		return "", "", errors.New("not a token to join with")
	}
	return c.Video.Room, c.Subject, nil
}

// call runs a RoomService method. Something it does not find is errNobody.
func (l *livekit) call(ctx context.Context, method string, g grant, in, out any) error {
	body, err := json.Marshal(in)
	if err != nil {
		return err
	}
	token, err := l.sign(tokenClaims{Video: g}, "control-plane", time.Minute, time.Now())
	if err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, l.base.String()+"/twirp/livekit.RoomService/"+method, bytes.NewReader(body))
	if err != nil {
		return err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")
	res, err := l.http.Do(req)
	if err != nil {
		return err
	}
	defer res.Body.Close()
	answer, err := io.ReadAll(io.LimitReader(res.Body, 8<<20))
	if err != nil {
		return err
	}
	if res.StatusCode == http.StatusNotFound && bytes.Contains(answer, []byte("not_found")) {
		return errNobody
	}
	if res.StatusCode != http.StatusOK {
		return fmt.Errorf("livekit %s: %s: %.200s", method, res.Status, answer)
	}
	if out == nil {
		return nil
	}
	return json.Unmarshal(answer, out)
}

// rooms returns how many people are in each open room.
func (l *livekit) rooms(ctx context.Context) (map[string]int, error) {
	var out struct {
		Rooms []struct {
			Name            string `json:"name"`
			NumParticipants int    `json:"num_participants"`
		} `json:"rooms"`
	}
	if err := l.call(ctx, "ListRooms", grant{RoomList: true}, struct{}{}, &out); err != nil {
		return nil, err
	}
	rooms := make(map[string]int, len(out.Rooms))
	for _, r := range out.Rooms {
		rooms[r.Name] = r.NumParticipants
	}
	return rooms, nil
}

// participants returns the identities of the people in a room.
func (l *livekit) participants(ctx context.Context, room string) ([]string, error) {
	var out struct {
		Participants []struct {
			Identity string `json:"identity"`
		} `json:"participants"`
	}
	if err := l.call(ctx, "ListParticipants", admin(room), map[string]any{"room": room}, &out); err != nil {
		return nil, err
	}
	who := make([]string, 0, len(out.Participants))
	for _, p := range out.Participants {
		if userOf(p.Identity) != recorderName {
			who = append(who, p.Identity)
		}
	}
	return who, nil
}

func admin(room string) grant { return grant{Room: room, RoomAdmin: true} }

func (l *livekit) removeParticipant(ctx context.Context, room, identity string) error {
	return l.call(ctx, "RemoveParticipant", admin(room), map[string]any{"room": room, "identity": identity}, nil)
}

// mute turns a person's track off. Only they can turn it on again.
func (l *livekit) mute(ctx context.Context, room, identity, track string) error {
	return l.call(ctx, "MutePublishedTrack", admin(room),
		map[string]any{"room": room, "identity": identity, "track_sid": track, "muted": true}, nil)
}

func (l *livekit) setAttribute(ctx context.Context, room, identity, name, value string) error {
	return l.call(ctx, "UpdateParticipant", admin(room),
		map[string]any{"room": room, "identity": identity, "attributes": map[string]string{name: value}}, nil)
}

// sendData sends data to everybody in a room, as the server.
func (l *livekit) sendData(ctx context.Context, room, topic string, data []byte) error {
	return l.call(ctx, "SendData", admin(room),
		map[string]any{"room": room, "topic": topic, "data": data, "kind": "RELIABLE"}, nil)
}

func (l *livekit) deleteRoom(ctx context.Context, room string) error {
	return l.call(ctx, "DeleteRoom", grant{RoomCreate: true}, map[string]any{"room": room}, nil)
}
