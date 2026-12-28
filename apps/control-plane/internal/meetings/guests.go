package meetings

// Guests (ADR-018): people without an account who come into a meeting with a
// link of its own. What they hold is a pass for that one meeting, which nothing
// outside of this file takes: to the rest of the control plane a guest does not
// exist.

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/limit"
)

const (
	// guestPrefix begins a guest's user id. No account has it.
	guestPrefix = "guest_"
	// guestMark ends a guest's name wherever it shows. The server puts it
	// there, so nobody passes for a colleague by typing the colleague's name.
	guestMark    = " (misafir)"
	maxGuestName = 40 // characters

	// guestStay is how long somebody who was let in may come back without
	// asking again.
	guestStay = 12 * time.Hour
	// waitAway is how long somebody who waits may be silent: a browser hardly
	// runs a page that nobody looks at.
	waitAway   = 90 * time.Second
	maxWaiting = 20  // in front of one meeting
	maxGuests  = 100 // let into one meeting

	knocksPerHour  = 30 // from one address, at one meeting
	linesPerMinute = 30 // that one guest writes

	// guestsTopic tells the panels in a room that somebody waits, or stopped to.
	guestsTopic = "guests"
)

var (
	errNoLink  = errors.New("this link does not open a meeting")
	errNoGuest = errors.New("this pass is not known")
	errRefused = errors.New("the host did not let you in")
	errTooMany = errors.New("too many at once, try again later")
)

// GuestLink lets people without an account ask to be let into a meeting.
type GuestLink struct {
	Meeting string
	// Token is the secret in the link's address.
	Token string
	// Waits: the host lets in each guest. Otherwise they come in as soon as
	// somebody with an account is there.
	Waits bool
}

// Guest is somebody without an account who was let into a meeting.
type Guest struct {
	ID         string // like an account's
	Meeting    string
	Name       string // as it shows, with guestMark
	SecretHash string // of the secret half of the pass
	Admitted   time.Time
}

// GuestStore keeps links and who was let in (internal/store).
type GuestStore interface {
	GuestLinks() ([]GuestLink, error)
	SetGuestLink(l GuestLink) error
	DeleteGuestLink(meeting string) error
	Guests() ([]Guest, error)
	AddGuest(g Guest) error
	DeleteGuests(ids []string) error
}

// knock is somebody at the door.
type knock struct {
	Guest
	since   time.Time
	seen    time.Time
	refused bool
}

// guests is who comes to the meetings of a server without an account.
type guests struct {
	store  GuestStore
	knocks *limit.Limiter
	lines  *limit.Limiter

	mu      sync.Mutex
	links   map[string]GuestLink // by meeting
	inside  map[string]Guest     // by id
	waiting map[string]*knock    // by id
	// putOut are the meetings a guest was put out of, until they end.
	putOut map[string]bool
}

func openGuests(store GuestStore) (*guests, error) {
	if store == nil {
		return nil, errors.New("meetings: no place for guests")
	}
	links, err := store.GuestLinks()
	if err != nil {
		return nil, fmt.Errorf("links for guests: %w", err)
	}
	inside, err := store.Guests()
	if err != nil {
		return nil, fmt.Errorf("guests: %w", err)
	}
	g := &guests{
		store: store, knocks: limit.New(knocksPerHour, time.Hour), lines: limit.New(linesPerMinute, time.Minute),
		links: map[string]GuestLink{}, inside: map[string]Guest{}, waiting: map[string]*knock{}, putOut: map[string]bool{},
	}
	for _, l := range links {
		g.links[l.Meeting] = l
	}
	for _, who := range inside {
		g.inside[who.ID] = who
	}
	if err := g.sweep(time.Now()); err != nil {
		return nil, fmt.Errorf("guests who are gone: %w", err)
	}
	if len(g.inside) > 0 {
		g.sweepLater()
	}
	return g, nil
}

// sweepLater forgets who is let in by now once they have been there too long:
// their names are not kept until somebody else happens to knock.
func (g *guests) sweepLater() {
	time.AfterFunc(guestStay+time.Minute, func() {
		g.mu.Lock()
		defer g.mu.Unlock()
		_ = g.sweep(time.Now()) // the next knock tries again, and logs it
	})
}

func isGuest(user string) bool { return strings.HasPrefix(user, guestPrefix) }

func secretToken() (string, error) {
	b := make([]byte, 24)
	_, err := rand.Read(b)
	return base64.RawURLEncoding.EncodeToString(b), err
}

func hashOf(secret string) string {
	sum := sha256.Sum256([]byte(secret))
	return hex.EncodeToString(sum[:])
}

// opens tells whether a pass is that of g.
func (g Guest) opens(pass string) bool {
	_, secret, _ := strings.Cut(pass, ".")
	return subtle.ConstantTimeCompare([]byte(hashOf(secret)), []byte(g.SecretHash)) == 1
}

// sweep forgets who has gone away or stayed too long; g.mu is held.
func (g *guests) sweep(now time.Time) error {
	for id, k := range g.waiting {
		if now.Sub(k.seen) > waitAway {
			delete(g.waiting, id)
		}
	}
	return g.forget(func(who Guest) bool { return now.Sub(who.Admitted) > guestStay })
}

// forget takes the passes of some guests away; g.mu is held.
func (g *guests) forget(which func(Guest) bool) error {
	var ids []string
	for id, who := range g.inside {
		if which(who) {
			ids = append(ids, id)
			delete(g.inside, id)
		}
	}
	if len(ids) == 0 {
		return nil
	}
	return g.store.DeleteGuests(ids)
}

// empty takes the passes to a meeting away, from who is in it and who waits.
func (g *guests) empty(meeting string) error {
	g.mu.Lock()
	defer g.mu.Unlock()
	g.sendAway(meeting)
	delete(g.putOut, meeting)
	return g.forget(func(who Guest) bool { return who.Meeting == meeting })
}

// guarded tells whether nobody from outside comes into a meeting unasked.
func (g *guests) guarded(meeting string) bool {
	g.mu.Lock()
	defer g.mu.Unlock()
	return g.links[meeting].Waits || g.putOut[meeting]
}

// sendAway drops who waits in front of a meeting; g.mu is held.
func (g *guests) sendAway(meeting string) {
	for id, k := range g.waiting {
		if k.Meeting == meeting {
			delete(g.waiting, id)
		}
	}
}

// link returns the link of a meeting.
func (g *guests) link(meeting string) (GuestLink, bool) {
	g.mu.Lock()
	defer g.mu.Unlock()
	l, ok := g.links[meeting]
	return l, ok
}

// at counts who waits in front of a meeting.
func (g *guests) at(meeting string, now time.Time) int {
	g.mu.Lock()
	defer g.mu.Unlock()
	n := 0
	for _, k := range g.waiting {
		if k.Meeting == meeting && !k.refused && now.Sub(k.seen) <= waitAway {
			n++
		}
	}
	return n
}

// linked returns the meeting that a link opens.
func (s *Service) linked(token string) (Meeting, GuestLink, error) {
	s.guests.mu.Lock()
	var l GuestLink
	for _, known := range s.guests.links {
		if subtle.ConstantTimeCompare([]byte(known.Token), []byte(token)) == 1 {
			l = known
		}
	}
	s.guests.mu.Unlock()
	if l.Token == "" {
		return Meeting{}, l, errNoLink
	}
	m, err := s.find(l.Meeting)
	if errors.Is(err, ErrNotFound) {
		err = errNoLink
	}
	if err != nil {
		return m, l, err
	}
	// Nobody answers for a meeting whose host has no account any more.
	if _, ok := s.users.Get(m.HostID); !ok {
		return m, l, errNoLink
	}
	return m, l, nil
}

// guestName is the name a guest shows under, or false for one that is none.
func guestName(typed string) (string, bool) {
	// Characters that do not show could turn the mark around or push it away.
	typed = strings.Map(func(r rune) rune {
		if unicode.Is(unicode.Cf, r) || unicode.Is(unicode.Zl, r) || unicode.Is(unicode.Zp, r) {
			return -1
		}
		return r
	}, typed)
	name, ok := clean(typed, maxGuestName)
	return name + guestMark, ok && strings.ContainsFunc(name, unicode.IsLetter)
}

// knock puts somebody in front of the meeting that a link opens, and returns
// their pass. address is where they come from.
func (s *Service) knock(ctx context.Context, token, typed, address string) (string, Guest, error) {
	m, _, err := s.linked(token)
	if err != nil {
		return "", Guest{}, err
	}
	name, ok := guestName(typed)
	if !ok {
		return "", Guest{}, errBadRequest
	}
	if !m.EndedAt.IsZero() {
		return "", Guest{}, errEnded
	}
	id := make([]byte, 8)
	if _, err := rand.Read(id); err != nil {
		return "", Guest{}, err
	}
	secret, err := secretToken()
	if err != nil {
		return "", Guest{}, err
	}
	now := s.now()
	k := &knock{Guest: Guest{ID: guestPrefix + hex.EncodeToString(id), Meeting: m.ID, Name: name, SecretHash: hashOf(secret)}, since: now, seen: now}

	g := s.guests
	g.mu.Lock()
	if err := g.sweep(now); err != nil {
		s.opts.Log.Warnw("Could not forget guests who are gone", "error", err)
	}
	waiting, inside := 0, 0
	for _, other := range g.waiting {
		if other.Meeting == m.ID {
			waiting++
		}
	}
	for _, other := range g.inside {
		if other.Meeting == m.ID {
			inside++
		}
	}
	if waiting >= maxWaiting || inside >= maxGuests || !g.knocks.Take(m.ID+"|"+address) {
		g.mu.Unlock()
		return "", Guest{}, errTooMany
	}
	g.waiting[k.ID] = k
	g.mu.Unlock()
	s.opts.Log.Infow("A guest asks to come into a meeting", "meeting", m.ID, "guest", k.ID, "ip", address)
	s.tellOfGuests(ctx, m.ID)
	return k.ID + "." + secret, k.Guest, nil
}

// tellOfGuests has the panels in a room look who waits. It names nobody: other
// guests hear it too.
func (s *Service) tellOfGuests(ctx context.Context, meeting string) {
	if err := s.media.sendData(ctx, meeting, guestsTopic, []byte("{}")); err != nil && !errors.Is(err, errNobody) {
		s.opts.Log.Warnw("Could not tell a meeting of its guests", "meeting", meeting, "error", err)
	}
}

// waits answers somebody who waits: true while they do, false once they are in.
func (s *Service) waits(ctx context.Context, pass string) (Meeting, bool, error) {
	id, _, _ := strings.Cut(pass, ".")
	g := s.guests
	g.mu.Lock()
	k := g.waiting[id]
	if k == nil || !k.opens(pass) {
		g.mu.Unlock()
		_, m, err := s.inside(pass)
		return m, false, err
	}
	k.seen = s.now()
	l, meeting, refused := g.links[k.Meeting], k.Meeting, k.refused
	if refused {
		delete(g.waiting, id)
	}
	g.mu.Unlock()
	if refused {
		return Meeting{}, false, errRefused
	}
	m, err := s.find(meeting)
	if err == nil {
		err = s.mayEnter(m, id)
	}
	if err != nil || l.Waits {
		return m, true, err
	}
	here, err := s.Present(ctx, m.ID)
	if err != nil {
		return m, true, errMedia
	}
	for user := range here {
		if !isGuest(user) {
			return m, false, s.admit(m.ID, id)
		}
	}
	return m, true, nil
}

// admit lets in somebody who waits.
func (s *Service) admit(meeting, id string) error {
	g := s.guests
	g.mu.Lock()
	defer g.mu.Unlock()
	k := g.waiting[id]
	if k == nil || k.Meeting != meeting || k.refused {
		return errNobody
	}
	who := k.Guest
	who.Admitted = s.now()
	if err := g.store.AddGuest(who); err != nil {
		return err
	}
	delete(g.waiting, id)
	g.inside[id] = who
	g.sweepLater()
	return nil
}

// refuse sends somebody who waits away. They hear it when they ask next.
func (s *Service) refuse(meeting, id string) error {
	g := s.guests
	g.mu.Lock()
	defer g.mu.Unlock()
	k := g.waiting[id]
	if k == nil || k.Meeting != meeting {
		return errNobody
	}
	k.refused = true
	return nil
}

// admitted tells whether a guest was let into a meeting, and may still be there.
func (s *Service) admitted(meeting, id string) bool {
	s.guests.mu.Lock()
	defer s.guests.mu.Unlock()
	who, ok := s.guests.inside[id]
	return ok && who.Meeting == meeting && s.now().Sub(who.Admitted) <= guestStay
}

// inside returns the guest whose pass this is, and the meeting it is for.
func (s *Service) inside(pass string) (Guest, Meeting, error) {
	id, _, _ := strings.Cut(pass, ".")
	s.guests.mu.Lock()
	who, ok := s.guests.inside[id]
	s.guests.mu.Unlock()
	if !ok || !who.opens(pass) || !s.admitted(who.Meeting, id) {
		return Guest{}, Meeting{}, errNoGuest
	}
	m, err := s.find(who.Meeting)
	if err == nil {
		err = s.mayEnter(m, id)
	}
	return who, m, err
}

// putOutGuest takes a guest's pass away and disconnects them. From then on the
// host is asked about every guest: the link is still in that person's hands.
func (s *Service) putOutGuest(ctx context.Context, meeting, id string) error {
	g := s.guests
	g.mu.Lock()
	if g.inside[id].Meeting == meeting {
		g.putOut[meeting] = true
	}
	err := g.forget(func(who Guest) bool { return who.ID == id && who.Meeting == meeting })
	if l, ok := g.links[meeting]; ok && !l.Waits {
		l.Waits = true
		if e := g.store.SetGuestLink(l); e != nil {
			err = errors.Join(err, e)
		} else {
			g.links[meeting] = l
		}
	}
	g.mu.Unlock()
	err = errors.Join(err, s.putOut(ctx, meeting, id))
	s.tellOfGuests(ctx, meeting)
	return err
}

// joinAsGuest returns what LiveKit lets a guest in with. A guest sends picture
// and sound but no data: what goes through a shared computer's keyboard, or who
// may use it, never comes from somebody nobody knows.
func (s *Service) joinAsGuest(who Guest, m Meeting, device string) (string, string, error) {
	if !deviceID.MatchString(device) {
		return "", "", errBadRequest
	}
	no := false
	id := identity(who.ID, device)
	token, err := s.media.sign(tokenClaims{
		Name:     who.Name,
		Metadata: mustJSON(about{Guest: true, Link: true}),
		Video:    grant{Room: m.ID, RoomJoin: true, CanPublishData: &no},
	}, id, joinTTL, s.now())
	return token, id, err
}

// registerGuestRoutes mounts, on g for the host:
//
//	GET    /meetings/:id/guests          {link, waits, waiting: [{id, name, since}]}
//	PUT    /meetings/:id/guests          {on, waits} -> the same
//	POST   /meetings/:id/guests/:guest   {admit}
//
// and on public, for whoever holds the link. It is sent as {link}, and a pass
// as "Authorization: Bearer": neither is in an address that gets logged.
//
//	POST   /guests/look                  {link} -> what the meeting is
//	POST   /guests/knock                 {link, name} -> {pass, id}
//	GET    /guests/me                    {waiting, started, recording, and once they are in
//	                                     meeting_id}: also says "I am still here"
//	DELETE /guests/me                    stops waiting
//	POST   /guests/meetings/:id/join     like /meetings/:id/join
//	GET    /guests/meetings/:id/messages what was written since they were let in
//	POST   /guests/meetings/:id/messages
//	PUT    /guests/meetings/:id/hand
func (s *Service) registerGuestRoutes(g, public gin.IRoutes) {
	g.GET("/meetings/:id/guests", s.as(s.showGuests))
	g.PUT("/meetings/:id/guests", s.as(s.switchGuests))
	g.POST("/meetings/:id/guests/:guest", s.as(s.answerGuest))
	public.POST("/guests/look", s.answering(s.lookAsGuest))
	public.POST("/guests/knock", s.answering(s.knockAsGuest))
	public.GET("/guests/me", s.answering(s.waitAsGuest))
	public.DELETE("/guests/me", s.answering(s.stopWaiting))
	public.POST("/guests/meetings/:id/join", s.asGuest(func(c *gin.Context, who Guest, m Meeting) error {
		var req struct {
			Device string `json:"device"`
		}
		if err := read(c, &req); err != nil {
			return err
		}
		if _, err := s.live(c.Request.Context()); err != nil {
			return err
		}
		token, id, err := s.joinAsGuest(who, m, req.Device)
		if err != nil {
			return err
		}
		c.JSON(http.StatusOK, gin.H{"token": token, "identity": id})
		return nil
	}))
	public.GET("/guests/meetings/:id/messages", s.asGuest(func(c *gin.Context, who Guest, m Meeting) error {
		messages, err := s.store.Messages(m.ID, chatLimit)
		if err != nil {
			return err
		}
		since := who.Admitted.Truncate(time.Millisecond)
		messages = slices.DeleteFunc(messages, func(msg Message) bool { return msg.SentAt.Before(since) })
		c.JSON(http.StatusOK, gin.H{"messages": messages})
		return nil
	}))
	public.POST("/guests/meetings/:id/messages", s.asGuest(func(c *gin.Context, who Guest, m Meeting) error {
		var req struct {
			Text string `json:"text"`
		}
		if err := read(c, &req); err != nil {
			return err
		}
		if !s.guests.lines.Take(who.ID) {
			return errTooMany
		}
		msg, err := s.write(c.Request.Context(), m, who.ID, who.Name, req.Text)
		if err != nil {
			return err
		}
		c.JSON(http.StatusCreated, gin.H{"message": msg})
		return nil
	}))
	public.PUT("/guests/meetings/:id/hand", s.asGuest(func(c *gin.Context, who Guest, m Meeting) error {
		return s.showHand(c, m, who.ID)
	}))
}

func (s *Service) answering(handle func(*gin.Context) error) gin.HandlerFunc {
	return func(c *gin.Context) {
		c.Header("Cache-Control", "no-store")
		if err := handle(c); err != nil {
			s.fail(c, err)
		}
	}
}

func passOf(c *gin.Context) string {
	return strings.TrimPrefix(c.GetHeader("Authorization"), "Bearer ")
}

// asGuest runs a handler for a guest who was let into the meeting it is about.
func (s *Service) asGuest(handle func(*gin.Context, Guest, Meeting) error) gin.HandlerFunc {
	return s.answering(func(c *gin.Context) error {
		who, m, err := s.inside(passOf(c))
		if err != nil {
			return err
		}
		if m.ID != c.Param("id") {
			return ErrNotFound
		}
		return handle(c, who, m)
	})
}

type waitingView struct {
	ID    string    `json:"id"`
	Name  string    `json:"name"`
	Since time.Time `json:"since"`
}

func (s *Service) sendGuests(c *gin.Context, meeting string) {
	waiting := []waitingView{}
	now := s.now()
	g := s.guests
	g.mu.Lock()
	l := g.links[meeting]
	for _, k := range g.waiting {
		if k.Meeting == meeting && !k.refused && now.Sub(k.seen) <= waitAway {
			waiting = append(waiting, waitingView{ID: k.ID, Name: k.Name, Since: k.since.UTC()})
		}
	}
	g.mu.Unlock()
	slices.SortFunc(waiting, func(a, b waitingView) int { return a.Since.Compare(b.Since) })
	c.JSON(http.StatusOK, gin.H{"link": l.Token, "waits": l.Waits, "waiting": waiting})
}

// hostedMeeting is hosted for a meeting and not a call: a call has no guests.
func (s *Service) hostedMeeting(c *gin.Context, u *auth.User) (Meeting, error) {
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return m, err
	}
	if _, isCall, _ := s.callOf(m.ID, u.ID); isCall {
		return m, ErrNotFound
	}
	return m, nil
}

func (s *Service) showGuests(c *gin.Context, u *auth.User) error {
	m, err := s.hostedMeeting(c, u)
	if err != nil {
		return err
	}
	s.sendGuests(c, m.ID)
	return nil
}

func (s *Service) switchGuests(c *gin.Context, u *auth.User) error {
	var req struct {
		On    bool `json:"on"`
		Waits bool `json:"waits"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.hostedMeeting(c, u)
	if err != nil {
		return err
	}
	if err := s.setLink(m.ID, req.On, req.Waits); err != nil {
		return err
	}
	s.opts.Log.Infow("Link for guests changed", "meeting", m.ID, "by", u.ID, "on", req.On, "waits", req.Waits)
	s.sendGuests(c, m.ID)
	return nil
}

// setLink opens a meeting to guests, or closes it to new ones: the link then
// never works again.
func (s *Service) setLink(meeting string, on, waits bool) error {
	g := s.guests
	g.mu.Lock()
	defer g.mu.Unlock()
	l, had := g.links[meeting]
	if !on {
		if !had {
			return nil
		}
		if err := g.store.DeleteGuestLink(meeting); err != nil {
			return err
		}
		delete(g.links, meeting)
		g.sendAway(meeting)
		return nil
	}
	if !had {
		token, err := secretToken()
		if err != nil {
			return err
		}
		l = GuestLink{Meeting: meeting, Token: token}
	}
	l.Waits = waits
	if err := g.store.SetGuestLink(l); err != nil {
		return err
	}
	g.links[meeting] = l
	return nil
}

func (s *Service) answerGuest(c *gin.Context, u *auth.User) error {
	var req struct {
		Admit bool `json:"admit"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.hostedMeeting(c, u)
	if err != nil {
		return err
	}
	guest := c.Param("guest")
	if req.Admit {
		err = s.admit(m.ID, guest)
	} else {
		err = s.refuse(m.ID, guest)
	}
	if err != nil {
		return err
	}
	s.opts.Log.Infow("A guest was answered", "meeting", m.ID, "guest", guest, "admitted", req.Admit, "by", u.ID)
	s.tellOfGuests(c.Request.Context(), m.ID)
	s.sendGuests(c, m.ID)
	return nil
}

func (s *Service) lookAsGuest(c *gin.Context) error {
	var req struct {
		Link string `json:"link"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, l, err := s.linked(req.Link)
	if err != nil {
		return err
	}
	rooms, _ := s.live(c.Request.Context())
	v := s.viewOf(m, nil, rooms)
	c.JSON(http.StatusOK, gin.H{
		"title": v.Title, "host_name": v.HostName, "starts_at": v.Starts, "ended": v.Ended != nil,
		"started": v.People > 0, "recording": v.Recording, "waits": l.Waits, "secure_url": s.opts.SecureURL,
	})
	return nil
}

func (s *Service) knockAsGuest(c *gin.Context) error {
	var req struct {
		Link string `json:"link"`
		Name string `json:"name"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	pass, who, err := s.knock(c.Request.Context(), req.Link, req.Name, c.ClientIP())
	if err != nil {
		return err
	}
	c.JSON(http.StatusCreated, gin.H{"pass": pass, "id": who.ID})
	return nil
}

func (s *Service) waitAsGuest(c *gin.Context) error {
	m, waiting, err := s.waits(c.Request.Context(), passOf(c))
	if err != nil {
		return err
	}
	rooms, _ := s.live(c.Request.Context())
	answer := gin.H{"waiting": waiting, "started": rooms[m.ID] > 0, "recording": s.recording(m.ID)}
	if !waiting { // the address alone would open the meeting to an account
		answer["meeting_id"] = m.ID
	}
	c.JSON(http.StatusOK, answer)
	return nil
}

func (s *Service) stopWaiting(c *gin.Context) error {
	pass := passOf(c)
	id, _, _ := strings.Cut(pass, ".")
	g := s.guests
	g.mu.Lock()
	k := g.waiting[id]
	known := k != nil && k.opens(pass)
	if known {
		delete(g.waiting, id)
	}
	g.mu.Unlock()
	if known { // nobody else writes to it now
		s.tellOfGuests(c.Request.Context(), k.Meeting)
	}
	c.Status(http.StatusNoContent)
	return nil
}
