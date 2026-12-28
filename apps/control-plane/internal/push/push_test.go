package push

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/hkdf"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/golang-jwt/jwt/v5"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
)

func b64(t *testing.T, s string) []byte {
	t.Helper()
	b, err := decode(s)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

// The example of RFC 8291, section 5.
func TestSealsAsTheStandardSays(t *testing.T) {
	own, err := ecdh.P256().NewPrivateKey(b64(t, "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"))
	if err != nil {
		t.Fatal(err)
	}
	browser, err := ecdh.P256().NewPublicKey(b64(t, "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"))
	if err != nil {
		t.Fatal(err)
	}
	got, err := seal([]byte("When I grow up, I want to be a watermelon\x02"), browser, b64(t, "BTBZMqHH6r4Tts7J_aSIgg"), own, b64(t, "DGv6ra1nlYgDCS1FRnbzlw"))
	if err != nil {
		t.Fatal(err)
	}
	want := "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN"
	if s := base64.RawURLEncoding.EncodeToString(got); s != want {
		t.Fatalf("sealed as %s", s)
	}
}

// browser is a device, and its push service.
type browser struct {
	t       *testing.T
	address string
	key     *ecdh.PrivateKey
	auth    []byte
}

func newBrowser(t *testing.T, address string) *browser {
	key, err := ecdh.P256().GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	return &browser{t: t, address: address, key: key, auth: []byte("0123456789abcdef")}
}

// open is what the browser does with a message (RFC 8291 from the other side).
func (b *browser) open(body []byte) (title, text string, notification map[string]any) {
	b.t.Helper()
	salt, sender, sealed := body[:16], body[21:86], body[86:]
	public, err := ecdh.P256().NewPublicKey(sender)
	if err != nil {
		b.t.Fatal(err)
	}
	secret, _ := b.key.ECDH(public)
	secret, _ = hkdf.Key(sha256.New, secret, b.auth, "WebPush: info\x00"+string(b.key.PublicKey().Bytes())+string(sender), 32)
	key, _ := hkdf.Key(sha256.New, secret, salt, "Content-Encoding: aes128gcm\x00", 16)
	nonce, _ := hkdf.Key(sha256.New, secret, salt, "Content-Encoding: nonce\x00", 12)
	block, _ := aes.NewCipher(key)
	aead, _ := cipher.NewGCM(block)
	plain, err := aead.Open(nil, nonce, sealed, nil)
	if err != nil {
		b.t.Fatalf("the browser cannot open it: %v", err)
	}
	var message struct {
		WebPush      int            `json:"web_push"`
		Mutable      bool           `json:"mutable"`
		Notification map[string]any `json:"notification"`
	}
	if err := json.Unmarshal([]byte(strings.TrimSuffix(strings.TrimRight(string(plain), "\x00"), "\x02")), &message); err != nil {
		b.t.Fatal(err)
	}
	if message.WebPush != 8030 || !message.Mutable {
		b.t.Fatalf("Safari would not show %s", plain)
	}
	n := message.Notification
	return n["title"].(string), n["body"].(string), n
}

type request struct {
	url    string
	header http.Header
	body   []byte
}

// net is every push service there is.
type net struct {
	mu     sync.Mutex
	got    []request
	answer func(n int) int // the status for the nth request
}

func (n *net) RoundTrip(r *http.Request) (*http.Response, error) {
	body, _ := io.ReadAll(r.Body)
	n.mu.Lock()
	defer n.mu.Unlock()
	n.got = append(n.got, request{r.URL.String(), r.Header, body})
	status := http.StatusCreated
	if n.answer != nil {
		status = n.answer(len(n.got))
	}
	if status == 0 {
		return nil, errors.New("no route")
	}
	return &http.Response{StatusCode: status, Header: http.Header{}, Body: io.NopCloser(strings.NewReader(`{"reason":"Because"}`)), Request: r}, nil
}

func (n *net) wait(t *testing.T, count int) []request {
	t.Helper()
	for range 200 {
		n.mu.Lock()
		got := n.got
		n.mu.Unlock()
		if len(got) >= count {
			return got
		}
		time.Sleep(5 * time.Millisecond)
	}
	t.Fatalf("%d notifications never came", count)
	return nil
}

// kept is a Store.
type kept struct {
	key     []byte
	devices map[string]Device
}

func (k *kept) PushKey() ([]byte, error)    { return k.key, nil }
func (k *kept) SetPushKey(key []byte) error { k.key = key; return nil }
func (k *kept) Devices() (out []Device, _ error) {
	for _, d := range k.devices {
		out = append(out, d)
	}
	return out, nil
}
func (k *kept) SetDevice(d Device) error     { k.devices[d.ID] = d; return nil }
func (k *kept) DeleteDevice(id string) error { delete(k.devices, id); return nil }

func newService(t *testing.T, store *kept) (*Service, *net) {
	t.Helper()
	retries = []time.Duration{10 * time.Millisecond, 10 * time.Millisecond}
	trialAfter = 0
	s, err := New(store, "https://panel.test/", zap.NewNop().Sugar())
	if err != nil {
		t.Fatal(err)
	}
	n := &net{}
	s.client.Transport = n
	return s, n
}

const apple = "https://web.push.apple.com/secret-address"

func (b *browser) subscribe(s *Service, user string, text bool) string {
	b.t.Helper()
	d, err := s.add(user, b.address, b.key.PublicKey().Bytes(), b.auth, text)
	if err != nil {
		b.t.Fatal(err)
	}
	return d.ID
}

func TestSends(t *testing.T) {
	store := &kept{devices: map[string]Device{}}
	s, sent := newService(t, store)
	phone := newBrowser(t, apple)
	id := phone.subscribe(s, "ayse", false)
	n := Notice{Tag: "chat-1", Title: "Samet", Body: "Kapı şifresi 1234", Plain: "Yeni mesaj", Path: "/?sohbet=1", Unread: 3, For: time.Hour}
	s.Send(id, n)
	r := sent.wait(t, 1)[0]
	if r.url != apple || r.header.Get("TTL") != "3600" || r.header.Get("Urgency") != "high" || r.header.Get("Content-Encoding") != "aes128gcm" {
		t.Fatalf("sent %s %v", r.url, r.header)
	}
	if topic := r.header.Get("Topic"); len(topic) != 32 || strings.Trim(topic, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_") != "" {
		t.Fatalf("Apple takes no topic like %q", topic)
	}
	title, body, all := phone.open(r.body)
	if title != "Samet" || body != "Yeni mesaj" || all["navigate"] != "https://panel.test/?sohbet=1" || all["tag"] != "chat-1" {
		t.Fatalf("shows %v", all)
	}
	if d := all["data"].(map[string]any); d["path"] != "/?sohbet=1" || d["unread"] != 3.0 {
		t.Fatalf("data %v", d)
	}

	// The signature is of the key that browsers subscribed to, and for Apple only.
	token, key, _ := strings.Cut(strings.TrimPrefix(r.header.Get("Authorization"), "vapid t="), ", k=")
	if key != s.Key() {
		t.Fatalf("signed with %s", key)
	}
	public, err := ecdsa.ParseUncompressedPublicKey(elliptic.P256(), b64(t, key))
	if err != nil {
		t.Fatal(err)
	}
	claims := jwt.MapClaims{}
	if _, err := jwt.ParseWithClaims(token, claims, func(*jwt.Token) (any, error) { return public, nil }, jwt.WithAudience("https://web.push.apple.com"), jwt.WithExpirationRequired()); err != nil {
		t.Fatal(err)
	}
	if until, _ := claims.GetExpirationTime(); claims["sub"] != "https://panel.test" || time.Until(until.Time) > 24*time.Hour {
		t.Fatalf("claims %v", claims)
	}

	// The text may stand on this device from now on; its length does not show from outside.
	phone.subscribe(s, "ayse", true)
	s.Send(id, n)
	again := sent.wait(t, 2)[1]
	if _, body, _ := phone.open(again.body); body != "Kapı şifresi 1234" {
		t.Fatalf("shows %q", body)
	}
	if len(again.body) != len(r.body) || again.header.Get("Authorization") != r.header.Get("Authorization") {
		t.Fatal("another length, or signed anew")
	}

	// After a restart the browsers' subscriptions still fit.
	restarted, _ := newService(t, store)
	if restarted.Key() != s.Key() || len(restarted.Devices("ayse")) != 1 {
		t.Fatal("the key or the device did not stay")
	}
}

func TestTriesAgainAndForgets(t *testing.T) {
	store := &kept{devices: map[string]Device{}}
	s, sent := newService(t, store)
	phone := newBrowser(t, apple)
	id := phone.subscribe(s, "ayse", false)

	sent.answer = func(n int) int { return []int{503, 0, 201}[n-1] }
	s.Send(id, Notice{Tag: "a", Title: "bir", For: time.Minute})
	sent.wait(t, 3)

	// The end of a call does not wait behind the call, nor does the call come after it.
	release := make(chan struct{})
	sent.answer = func(n int) int {
		if n == 4 {
			<-release
			return 503
		}
		return 201
	}
	s.Send(id, Notice{Tag: "call", Title: "arıyor", For: time.Minute})
	for {
		s.mu.Lock()
		queue, busy := s.waiting[id]
		s.mu.Unlock()
		if busy && len(queue) == 0 {
			break // on its way
		}
		time.Sleep(time.Millisecond)
	}
	s.Send(id, Notice{Tag: "call", Title: "yine arıyor", For: time.Minute})
	s.Send(id, Notice{Tag: "call", Title: "cevapsız", For: time.Minute})
	close(release)
	got := sent.wait(t, 5)
	time.Sleep(50 * time.Millisecond)
	if title, _, _ := phone.open(got[4].body); title != "cevapsız" || len(sent.wait(t, 5)) != 5 {
		t.Fatalf("after the call came %q, %d in all", title, len(sent.got))
	}

	// A refusal that will not pass is not repeated; a device that is gone is forgotten.
	sent.answer = func(int) int { return 400 }
	s.Send(id, Notice{Tag: "b", For: time.Minute})
	sent.wait(t, 6)
	time.Sleep(50 * time.Millisecond)
	if len(sent.wait(t, 6)) != 6 || len(s.Devices("ayse")) != 1 {
		t.Fatal("tried again, or forgotten")
	}
	sent.answer = func(int) int { return 410 }
	s.Send(id, Notice{Tag: "c", For: time.Minute})
	sent.wait(t, 7)
	for range 100 {
		if len(s.Devices("ayse")) == 0 {
			break
		}
		time.Sleep(time.Millisecond)
	}
	if len(s.Devices("ayse")) != 0 || len(store.devices) != 0 {
		t.Fatal("a device that is gone stays")
	}
}

func TestDevices(t *testing.T) {
	s, _ := newService(t, &kept{devices: map[string]Device{}})
	gin.SetMode(gin.TestMode)
	router := gin.New()
	user := "ayse"
	s.RegisterRoutes(router.Group("", func(c *gin.Context) { c.Set(auth.CtxUserID, user) }))
	request := func(method, path, body string) (int, map[string]any) {
		w := httptest.NewRecorder()
		router.ServeHTTP(w, httptest.NewRequest(method, path, strings.NewReader(body)))
		out := map[string]any{}
		_ = json.Unmarshal(w.Body.Bytes(), &out)
		return w.Code, out
	}
	b := newBrowser(t, apple)
	subscribe := func(address string) (int, map[string]any) {
		body, _ := json.Marshal(map[string]any{"text": true, "subscription": map[string]any{
			"endpoint": address, "expirationTime": nil,
			"keys": map[string]string{"p256dh": base64.URLEncoding.EncodeToString(b.key.PublicKey().Bytes()), "auth": base64.RawURLEncoding.EncodeToString(b.auth)},
		}})
		return request("PUT", "/push/device", string(body))
	}

	// The server only ever writes to push services.
	for _, address := range []string{
		"https://127.0.0.1/", "https://livekit:7880/", "https://push.apple.com.evil.test/x", "https://evilpush.apple.com/x",
		"https://web.push.apple.com:8443/x", "https://fcm.googleapis.com@evil.test/",
	} {
		if status, out := subscribe(address); status != 400 {
			t.Errorf("%s was taken: %d %v", address, status, out)
		}
	}
	for _, address := range []string{"http://web.push.apple.com/x", "", apple + strings.Repeat("x", 3000)} {
		if status, out := subscribe(address); status != 400 || out["code"] != "bad_request" {
			t.Errorf("%.40s: %d %v", address, status, out)
		}
	}
	for _, address := range []string{"https://fcm.googleapis.com/fcm/send/x", "https://updates.push.services.mozilla.com/wpush/v2/x", "https://wns2-am3p.notify.windows.com/w/?token=x"} {
		if status, out := subscribe(address); status != 200 {
			t.Errorf("%s: %d %v", address, status, out)
		}
	}
	if status, _ := request("PUT", "/push/device", `{"subscription":{"endpoint":"`+apple+`","keys":{"p256dh":"AAAA","auth":"AAAA"}}}`); status != 400 {
		t.Errorf("a wrong key: %d", status)
	}

	_, out := subscribe(apple)
	id := out["id"].(string)
	user = "samet"
	if status, _ := request("DELETE", "/push/devices/"+id, ""); status != 404 || len(s.Devices("ayse")) != 4 {
		t.Fatal("somebody else turned it off")
	}
	if status, _ := request("POST", "/push/devices/"+id+"/try", ""); status != 404 {
		t.Fatal("somebody else tried it")
	}
	// Whoever signs in on it next takes it over.
	if _, out := subscribe(apple); out["id"] != id || len(s.Devices("ayse")) != 3 || len(s.Devices("samet")) != 1 {
		t.Fatal("the device still tells the one before")
	}
	if status, _ := request("DELETE", "/push/devices/"+id, ""); status != 204 || len(s.Devices("samet")) != 0 {
		t.Fatal("not turned off")
	}

	for i := range maxDevices + 5 {
		subscribe(fmt.Sprintf("%s/%d", apple, i))
	}
	if n := len(s.Devices("samet")); n != maxDevices {
		t.Fatalf("%d devices", n)
	}
	s.Forget("samet")
	if len(s.Devices("samet")) != 0 || len(s.Devices("ayse")) != 3 {
		t.Fatal("forgot the wrong ones")
	}
	var off *Service
	off.Forget("samet")
	off.RegisterRoutes(router)
}

func TestTrial(t *testing.T) {
	s, sent := newService(t, &kept{devices: map[string]Device{}})
	gin.SetMode(gin.TestMode)
	router := gin.New()
	s.RegisterRoutes(router.Group("", func(c *gin.Context) { c.Set(auth.CtxUserID, "ayse") }))
	phone := newBrowser(t, apple)
	id := phone.subscribe(s, "ayse", false)
	try := func() (int, string) {
		w := httptest.NewRecorder()
		router.ServeHTTP(w, httptest.NewRequest("POST", "/push/devices/"+id+"/try", nil))
		return w.Code, w.Body.String()
	}
	if status, body := try(); status != 204 {
		t.Fatalf("%d %s", status, body)
	}
	if _, body, _ := phone.open(sent.got[0].body); !strings.Contains(body, "çalışıyor") {
		t.Fatalf("shows %q", body)
	}
	for status, want := range map[int]string{403: "web.push.apple.com answered 403 {\\\"reason\\\":\\\"Because\\\"}", 0: "push_unreachable"} {
		sent.answer = func(int) int { return status }
		if code, body := try(); code != 502 || !strings.Contains(body, want) || strings.Contains(body, "secret-address") {
			t.Errorf("%d: %d %s", status, code, body)
		}
	}
	sent.answer = func(int) int { return 410 }
	if code, body := try(); code != 502 || !strings.Contains(body, "no_device") || len(s.Devices("ayse")) != 0 {
		t.Errorf("gone: %d %s", code, body)
	}
}
