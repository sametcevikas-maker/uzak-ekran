// Package push tells people about calls and messages while their panel is
// closed (ADR-020): Web Push, through the service of whoever makes the browser.
// That service learns that something came and for which device, not what.
package push

import (
	"bytes"
	"context"
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/limit"
)

const (
	// maxDevices is how many devices of one account get notifications.
	maxDevices = 20
	// maxAddress is longer than any push service's addresses.
	maxAddress = 2048
	postWait   = 10 * time.Second
)

// services are the push services of the browsers there are. The server sends to
// no other address: a browser, or whoever pretends to be one, names it.
var services = []string{
	"fcm.googleapis.com",         // Chrome, Edge on Android, Samsung, Opera
	".push.apple.com",            // Safari, and everything on an iPhone
	".push.services.mozilla.com", // Firefox
	".notify.windows.com",        // Edge on Windows
}

// retries is how long to wait before trying again when a push service does not
// take a notification just now. A variable for the tests.
var retries = []time.Duration{time.Second, 5 * time.Second, 30 * time.Second}

var (
	errBadDevice  = errors.New("not a push subscription")
	errNoService  = errors.New("this browser's push service is not known here")
	errNoDevice   = errors.New("no such device")
	errOften      = errors.New("too many trials")
	errUnanswered = errors.New("the push service does not answer")
)

// Device is a browser that somebody turned notifications on in.
type Device struct {
	ID   string // made from Address
	User string
	// Address is where its push service takes messages. Whoever knows it can
	// send some, so it stays out of logs.
	Address string
	Key     []byte // the browser's public key
	Auth    []byte // a secret the browser made
	// Text is whether what was written may stand on its lock screen.
	Text bool
	// SeenAt is when a panel on it last said that it wants notifications.
	SeenAt time.Time
}

// Notice is a notification.
type Notice struct {
	// Tag is what it is about. A device shows one notification for a tag: the last.
	Tag   string
	Title string
	Body  string
	// Plain is the body for devices that do not show what was written; Body when empty.
	Plain string
	// Path is what a tap opens in the panel.
	Path string
	// Silent makes no sound.
	Silent bool
	// Unread is the number on the panel's icon.
	Unread int
	// For is how long it is worth delivering.
	For time.Duration
}

// Store keeps the devices and the server's key (internal/store).
type Store interface {
	// PushKey returns nil when there is none yet.
	PushKey() ([]byte, error)
	SetPushKey(key []byte) error
	Devices() ([]Device, error)
	SetDevice(d Device) error
	DeleteDevice(id string) error
}

// Service sends notifications. A nil *Service is one that is not set up.
type Service struct {
	store  Store
	panel  string // its https address
	signer *signer
	client *http.Client
	log    *zap.SugaredLogger
	trials *limit.Limiter

	mu      sync.Mutex
	devices map[string]Device
	// waiting has what is still to be sent to a device. A device is in it while
	// something is on its way there: one after the other, so that the end of a
	// call does not overtake the call.
	waiting map[string][]Notice
}

// New returns the notifications kept in store. panel is the panel's https
// address: browsers give notifications to no other, and push services ask for a
// contact.
func New(store Store, panel string, log *zap.SugaredLogger) (*Service, error) {
	raw, err := store.PushKey()
	if err != nil {
		return nil, err
	}
	var key *ecdsa.PrivateKey
	if raw == nil {
		if key, err = ecdsa.GenerateKey(elliptic.P256(), rand.Reader); err != nil {
			return nil, err
		}
		if raw, err = key.Bytes(); err != nil {
			return nil, err
		}
		err = store.SetPushKey(raw)
	} else {
		key, err = ecdsa.ParseRawPrivateKey(elliptic.P256(), raw)
	}
	if err != nil {
		return nil, err
	}
	s := &Service{
		store: store, panel: strings.TrimRight(panel, "/"), log: log, trials: limit.New(10, time.Minute),
		client: &http.Client{
			Timeout:       postWait,
			CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		},
		devices: map[string]Device{}, waiting: map[string][]Notice{},
	}
	if s.signer, err = newSigner(key, s.panel); err != nil {
		return nil, err
	}
	devices, err := store.Devices()
	if err != nil {
		return nil, err
	}
	for _, d := range devices {
		s.devices[d.ID] = d
	}
	return s, nil
}

// Key is the server's public key, which a browser subscribes to.
func (s *Service) Key() string { return s.signer.public }

// Devices lists the devices of an account, by id.
func (s *Service) Devices(user string) []string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.of(user)
}

// of is Devices for whoever holds s.mu, the one seen longest ago first.
func (s *Service) of(user string) []string {
	var out []string
	for id, d := range s.devices {
		if d.User == user {
			out = append(out, id)
		}
	}
	slices.SortFunc(out, func(a, b string) int { return s.devices[a].SeenAt.Compare(s.devices[b].SeenAt) })
	return out
}

// serviceOf returns the push service an address belongs to, as https://host.
func serviceOf(address string) (string, error) {
	u, err := url.Parse(address)
	if err != nil || len(address) > maxAddress || u.Scheme != "https" || u.User != nil {
		return "", errBadDevice
	}
	// With its port, which none of them has.
	if !slices.ContainsFunc(services, func(known string) bool {
		return u.Host == known || strings.HasPrefix(known, ".") && strings.HasSuffix(u.Host, known)
	}) {
		return "", errNoService
	}
	return "https://" + u.Host, nil
}

// add saves a device, or that it is still there. One that was somebody else's
// is now this account's: a browser has one address, whoever signs in.
func (s *Service) add(user, address string, key, auth []byte, text bool) (Device, error) {
	if _, err := serviceOf(address); err != nil {
		return Device{}, err
	}
	if _, err := ecdh.P256().NewPublicKey(key); err != nil || len(auth) != authSize {
		return Device{}, errBadDevice
	}
	sum := sha256.Sum256([]byte(address))
	d := Device{ID: hex.EncodeToString(sum[:12]), User: user, Address: address, Key: key, Auth: auth, Text: text, SeenAt: time.Now()}
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := s.store.SetDevice(d); err != nil {
		return Device{}, err
	}
	s.devices[d.ID] = d
	if all := s.of(user); len(all) > maxDevices {
		for _, id := range all[:len(all)-maxDevices] {
			s.drop(id)
		}
	}
	return d, nil
}

// drop forgets a device; for whoever holds s.mu.
func (s *Service) drop(id string) {
	delete(s.devices, id)
	if err := s.store.DeleteDevice(id); err != nil {
		s.log.Errorw("A device that gets notifications was not deleted", "device", id, "error", err)
	}
}

func (s *Service) remove(user, id string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.devices[id].User != user {
		return errNoDevice
	}
	s.drop(id)
	return nil
}

// Forget ends the notifications of an account on all of its devices: it was
// deleted, or whoever knew the old password is out. A panel that is still
// signed in turns them on again by itself.
func (s *Service) Forget(user string) {
	if s == nil {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	for _, id := range s.of(user) {
		s.drop(id)
	}
}

// Send tells a device, in its own time. What waits for it with the same tag is
// not sent any more.
func (s *Service) Send(device string, n Notice) {
	s.mu.Lock()
	defer s.mu.Unlock()
	queue, busy := s.waiting[device]
	queue = slices.DeleteFunc(queue, func(o Notice) bool { return o.Tag == n.Tag })
	s.waiting[device] = append(queue, n)
	if !busy {
		go s.sendAll(device)
	}
}

func (s *Service) sendAll(device string) {
	for {
		s.mu.Lock()
		queue := s.waiting[device]
		d, known := s.devices[device]
		if len(queue) == 0 || !known {
			delete(s.waiting, device)
			s.mu.Unlock()
			return
		}
		n := queue[0]
		s.waiting[device] = queue[1:]
		s.mu.Unlock()
		s.deliver(d, n)
	}
}

// deliver sends a notification, and again while the push service is out of
// order, unless a newer one with the same tag waits.
func (s *Service) deliver(d Device, n Notice) {
	until := time.Now().Add(n.For)
	for try := 0; ; try++ {
		err := s.post(d, n)
		if err == nil {
			return
		}
		var refused *refusal
		again := !errors.As(err, &refused) || refused.passing()
		if !again || try == len(retries) || time.Now().Add(retries[try]).After(until) || s.outdated(d.ID, n.Tag) {
			s.log.Warnw("Notification not sent", "device", d.ID, "user", d.User, "error", err)
			return
		}
		time.Sleep(retries[try])
		if s.outdated(d.ID, n.Tag) {
			return
		}
	}
}

func (s *Service) outdated(device, tag string) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return slices.ContainsFunc(s.waiting[device], func(n Notice) bool { return n.Tag == tag })
}

// refusal is what a push service said instead of taking a notification.
type refusal struct {
	Service string
	Status  int
	Reason  string
}

func (r *refusal) Error() string {
	return strings.TrimSpace(fmt.Sprintf("%s answered %d %s", r.Service, r.Status, r.Reason))
}

// passing is a refusal that may be over in a moment.
func (r *refusal) passing() bool { return r.Status == http.StatusTooManyRequests || r.Status >= 500 }

// gone is one because the device wants no notifications any more.
func (r *refusal) gone() bool { return r.Status == http.StatusNotFound || r.Status == http.StatusGone }

// message is a notification as Safari shows it by itself ("declarative web
// push"); elsewhere, and on Safari too as long as that works, the panel's
// service worker (public/sw.js) reads the same and shows it.
func (s *Service) message(d Device, n Notice) ([]byte, error) {
	body := n.Body
	if !d.Text && n.Plain != "" {
		body = n.Plain
	}
	return json.Marshal(map[string]any{
		"web_push": 8030, // says that the rest is in this form
		"mutable":  true, // the service worker gets it first
		"notification": map[string]any{
			"title": n.Title, "body": body, "lang": "tr", "tag": n.Tag, "silent": n.Silent, "navigate": s.panel + n.Path,
			"data": map[string]any{"path": n.Path, "unread": n.Unread},
		},
	})
}

// post hands a notification to the device's push service, once.
func (s *Service) post(d Device, n Notice) error {
	message, err := s.message(d, n)
	if err != nil {
		return err
	}
	body, err := encrypt(message, d)
	if err != nil {
		return err
	}
	service, err := serviceOf(d.Address)
	if err != nil {
		return err
	}
	signed, err := s.signer.header(service, time.Now())
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), postWait)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, d.Address, bytes.NewReader(body))
	if err != nil {
		return errBadDevice // the error would have the address in it
	}
	topic := sha256.Sum256([]byte(n.Tag))
	req.Header.Set("Authorization", signed)
	req.Header.Set("Content-Type", "application/octet-stream")
	req.Header.Set("Content-Encoding", "aes128gcm")
	req.Header.Set("TTL", strconv.Itoa(max(1, int(n.For.Seconds()))))
	// A phone that saves power gets the others when it wakes up.
	req.Header.Set("Urgency", "high")
	// While the device is off, the push service keeps only the last one.
	req.Header.Set("Topic", base64.RawURLEncoding.EncodeToString(topic[:24]))
	res, err := s.client.Do(req)
	if err != nil {
		var failed *url.Error
		if errors.As(err, &failed) {
			err = failed.Err // without the address
		}
		return fmt.Errorf("%w: %s: %w", errUnanswered, service, err)
	}
	defer res.Body.Close()
	if res.StatusCode/100 == 2 {
		return nil
	}
	said, _ := io.ReadAll(io.LimitReader(res.Body, 300))
	refused := &refusal{Service: strings.TrimPrefix(service, "https://"), Status: res.StatusCode, Reason: strings.ToValidUTF8(string(said), "")}
	if refused.gone() {
		s.mu.Lock()
		if s.devices[d.ID].Address == d.Address {
			s.drop(d.ID)
		}
		s.mu.Unlock()
	}
	return refused
}
