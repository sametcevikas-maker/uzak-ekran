package meetings

import (
	"errors"
	"net/http"
	"net/http/httputil"
	"os"
	"regexp"
	"slices"
	"strings"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/links"
	"uzek.local/control-plane/internal/recorder"
)

// ProxyPath is where browsers reach LiveKit's signaling, on the control plane.
const ProxyPath = "/livekit"

var statuses = []struct {
	err    error
	status int
	code   string
}{
	{ErrNotFound, http.StatusNotFound, "meeting_not_found"},
	{errEnded, http.StatusGone, "ended"},
	{errRemoved, http.StatusForbidden, "removed"},
	{errDoor, http.StatusForbidden, "door"},
	{errNotHost, http.StatusForbidden, "not_host"},
	{errNotJoined, http.StatusForbidden, "not_joined"},
	{errGuest, http.StatusForbidden, "guest"},
	{errBadRequest, http.StatusBadRequest, "bad_request"},
	{errNobody, http.StatusNotFound, "not_in_meeting"},
	{errMedia, http.StatusServiceUnavailable, "media_down"},
	{errNoRecordings, http.StatusConflict, "no_recordings"},
	{errNoRecording, http.StatusNotFound, "recording_not_found"},
	{errRecording, http.StatusConflict, "recording"},
	{errDiskFull, http.StatusInsufficientStorage, "disk_full"},
	{errQuota, http.StatusInsufficientStorage, "quota"},
	{ErrNoFeed, http.StatusNotFound, "no_calendar"},
	{errNoLink, http.StatusNotFound, "no_link"},
	{errNoGuest, http.StatusUnauthorized, "no_guest"},
	{errRefused, http.StatusForbidden, "refused"},
	{errTooMany, http.StatusTooManyRequests, "too_many"},
}

// RegisterRoutes mounts the API on g, which has to let in KindUser and
// KindMeeting tokens only, and on public, for links that need none. s may be
// nil: the panel then learns that there are no meetings on this server.
//
//	GET    /meetings                          {available, can_create, secure_url, media, meetings}
//	POST   /meetings                          {title, invited: [user id], starts_at?, minutes,
//	                                          zone, repeat, every, days, until}
//	GET    /meetings/people                   who can be invited
//	GET    /meetings/:id                      what somebody with the link sees first
//	PUT    /meetings/:id                      host: like POST
//	PUT    /meetings/:id/skipped              {at, skipped}: host; one time of a meeting that repeats
//	DELETE /meetings/:id                      host: also deletes the chat
//	POST   /meetings/:id/join                 {name, device} -> {token, identity}
//	GET    /meetings/:id/emails               {emails: {user id: email}} of the accounts in it
//	POST   /meetings/:id/end                  host
//	GET    /meetings/:id/messages
//	POST   /meetings/:id/messages             {name, text}
//	PUT    /meetings/:id/hand                 {device, raised}
//	POST   /meetings/:id/participants/:who/mute  {track}: host
//	DELETE /meetings/:id/participants/:who    host
//	POST   /meetings/:id/recording            {on}: host; in a call, everybody
//	GET    /meetings/recordings               {recordings}: what one may watch
//	DELETE /meetings/recordings/:recording    host
//	POST   /meetings/recordings/:recording/link  -> {link, moments}
//	GET    /meetings/recordings/play/:link/:name  public: the video. The name is
//	                                          what a download is called
//	GET    /meetings/calendar?from=&to=       {meetings, occurrences}
//	POST   /meetings/:id/ics                  -> {link}
//	GET    /meetings/ics/:link/:name          public: the meeting for another calendar
//	GET    /meetings/feed                     {token}: of the address of one's calendar, or ""
//	POST   /meetings/feed                     {on}: a new one, or none -> {token}
//	GET    /meetings/feed/:token/:name        public: all of a person's meetings
//
// Those for guests are at registerGuestRoutes.
func (s *Service) RegisterRoutes(g, public gin.IRoutes) {
	if s == nil {
		g.GET("/meetings", func(c *gin.Context) {
			c.JSON(http.StatusOK, gin.H{"available": false, "meetings": []view{}})
		})
		return
	}
	g.GET("/meetings", s.as(s.list))
	g.POST("/meetings", s.as(s.createMeeting))
	g.GET("/meetings/people", s.as(s.listPeople))
	g.GET("/meetings/:id", s.as(s.show))
	g.DELETE("/meetings/:id", s.as(s.deleteMeeting))
	g.POST("/meetings/:id/join", s.as(s.joinMeeting))
	g.GET("/meetings/:id/emails", s.as(s.showEmails))
	g.POST("/meetings/:id/end", s.as(s.endMeeting))
	g.GET("/meetings/:id/messages", s.as(s.listMessages))
	g.POST("/meetings/:id/messages", s.as(s.addMessage))
	g.PUT("/meetings/:id/hand", s.as(s.raiseHand))
	g.POST("/meetings/:id/participants/:who/mute", s.as(s.muteParticipant))
	g.DELETE("/meetings/:id/participants/:who", s.as(s.removeParticipant))
	g.POST("/meetings/:id/recording", s.as(s.switchRecording))
	g.GET("/meetings/recordings", s.as(s.listRecordings))
	g.DELETE("/meetings/recordings/:recording", s.as(s.removeRecording))
	g.POST("/meetings/recordings/:recording/link", s.as(s.linkRecording))
	g.PUT("/meetings/:id", s.as(s.changeMeeting))
	g.PUT("/meetings/:id/skipped", s.as(s.skipMeeting))
	g.GET("/meetings/calendar", s.as(s.showCalendar))
	g.POST("/meetings/:id/ics", s.as(s.linkEvent))
	g.GET("/meetings/feed", s.as(s.showFeed))
	g.POST("/meetings/feed", s.as(s.switchFeed))
	public.GET("/meetings/ics/:link/:name", s.openEvent)
	public.GET("/meetings/feed/:token/:name", s.openFeed)
	public.GET("/meetings/recordings/play/:link/:name", s.playRecording)
	public.HEAD("/meetings/recordings/play/:link/:name", s.playRecording)
	s.registerGuestRoutes(g, public)
}

// as runs a handler with the signed-in account, as the store knows it now.
func (s *Service) as(handle func(*gin.Context, *auth.User) error) gin.HandlerFunc {
	return func(c *gin.Context) {
		u, ok := s.users.Get(c.GetString(auth.CtxUserID))
		if !ok {
			c.AbortWithStatusJSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
			return
		}
		if err := handle(c, u); err != nil {
			s.fail(c, err)
		}
	}
}

func (s *Service) fail(c *gin.Context, err error) {
	for _, e := range statuses {
		if errors.Is(err, e.err) {
			c.AbortWithStatusJSON(e.status, gin.H{"code": e.code, "error": e.err.Error()})
			return
		}
	}
	s.opts.Log.Errorw("Meeting request failed", "method", c.Request.Method, "path", c.FullPath(), "error", err)
	c.AbortWithStatusJSON(http.StatusInternalServerError, gin.H{"code": "internal", "error": "internal error"})
}

// maxBody is enough for the longest chat message in any script.
const maxBody = 64 << 10

func read(c *gin.Context, into any) error {
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, maxBody)
	if err := c.ShouldBindJSON(into); err != nil {
		return errBadRequest
	}
	return nil
}

func (s *Service) list(c *gin.Context, u *auth.User) error {
	mine, err := s.store.MeetingsOf(u.ID, allMeetings)
	if err != nil {
		return err
	}
	rooms, mediaErr := s.live(c.Request.Context())
	recordings := map[string]int{}
	for _, r := range s.recordingsFor(u) {
		if r.End != "" {
			recordings[r.Meeting]++
		}
	}
	out := make([]view, 0, len(mine))
	for _, m := range mine {
		if _, isCall, _ := s.callOf(m.ID, u.ID); !isCall { // calls are in the chat
			v := s.viewOf(m, u, rooms)
			v.Recordings = recordings[m.ID]
			out = append(out, v)
		}
	}
	// One that repeats is as new as its next time, however old it is.
	slices.SortStableFunc(out, func(a, b view) int { return b.when().Compare(a.when()) })
	out = out[:min(len(out), listLimit)]
	c.JSON(http.StatusOK, gin.H{
		"available": true, "media": mediaErr == nil, "can_create": u.Role != auth.RoleMeeting,
		"name": u.DisplayName(), "secure_url": s.opts.SecureURL, "meetings": out,
	})
	return nil
}

func (s *Service) createMeeting(c *gin.Context, u *auth.User) error {
	var req planRequest
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.create(u, req)
	if err != nil {
		return err
	}
	s.opts.Log.Infow("Meeting created", "meeting", m.ID, "by", u.ID, "invited", len(req.Invited))
	c.JSON(http.StatusCreated, gin.H{"meeting": s.viewOf(m, u, nil)})
	return nil
}

func (s *Service) listPeople(c *gin.Context, u *auth.User) error {
	if u.Role == auth.RoleMeeting {
		return errGuest
	}
	c.JSON(http.StatusOK, gin.H{"people": s.people(u)})
	return nil
}

func (s *Service) show(c *gin.Context, u *auth.User) error {
	m, err := s.find(c.Param("id"))
	if err != nil {
		return err
	}
	chat, isCall, allowed := s.callOf(m.ID, u.ID)
	if isCall && !allowed {
		return ErrNotFound
	}
	rooms, _ := s.live(c.Request.Context())
	view := s.viewOf(m, u, rooms)
	view.ChatID = chat
	answer := gin.H{"meeting": view, "name": u.DisplayName(), "secure_url": s.opts.SecureURL}
	if view.IsHost {
		people, err := s.store.People(m.ID)
		if err != nil {
			return err
		}
		answer["invited"] = slices.DeleteFunc(people, func(id string) bool {
			_, known := s.users.Get(id)
			return id == m.HostID || !known
		})
	}
	c.JSON(http.StatusOK, answer)
	return nil
}

func (s *Service) deleteMeeting(c *gin.Context, u *auth.User) error {
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	if err := s.setLink(m.ID, false, false); err != nil {
		return err
	}
	if err := s.store.DeleteMeeting(m.ID); err != nil {
		return err
	}
	if err := s.dropPlan(m.ID); err != nil {
		s.opts.Log.Warnw("Plan of a deleted meeting not deleted", "meeting", m.ID, "error", err)
	}
	s.opts.Log.Infow("Meeting deleted", "meeting", m.ID, "by", u.ID)
	// Nobody gets into the room any more; whoever is in it is put out.
	if err := s.closeRoom(c.Request.Context(), m.ID); err != nil {
		s.opts.Log.Warnw("Room of a deleted meeting not closed", "meeting", m.ID, "error", err)
	}
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) joinMeeting(c *gin.Context, u *auth.User) error {
	var req struct {
		Name   string `json:"name"`
		Device string `json:"device"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	token, who, err := s.join(c.Request.Context(), c.Param("id"), u, req.Name, req.Device)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"token": token, "identity": who})
	return nil
}

// showEmails tells people with an account who the others with one are: the name
// that shows is whatever they typed. Guests do not learn it, and people from
// other companies than the host's only learn that of their own colleagues.
func (s *Service) showEmails(c *gin.Context, u *auth.User) error {
	m, err := s.joined(c.Param("id"), u)
	if err == nil {
		err = s.mayEnter(m, u.ID)
	}
	if err != nil {
		return err
	}
	here, err := s.Present(c.Request.Context(), m.ID)
	if err != nil {
		return errMedia
	}
	emails, all := map[string]string{}, s.hosts(m, u) || s.colleague(m, u)
	for id := range here {
		if p, ok := s.users.Get(id); ok && (all || p.Company == u.Company) {
			emails[id] = p.Email
		}
	}
	c.JSON(http.StatusOK, gin.H{"emails": emails})
	return nil
}

func (s *Service) endMeeting(c *gin.Context, u *auth.User) error {
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	if err := s.end(c.Request.Context(), m); err != nil {
		return err
	}
	s.opts.Log.Infow("Meeting ended", "meeting", m.ID, "by", u.ID)
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) listMessages(c *gin.Context, u *auth.User) error {
	m, err := s.joined(c.Param("id"), u)
	if err != nil {
		return err
	}
	messages, err := s.store.Messages(m.ID, chatLimit)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"messages": messages})
	return nil
}

func (s *Service) addMessage(c *gin.Context, u *auth.User) error {
	var req struct {
		Name string `json:"name"`
		Text string `json:"text"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	msg, err := s.say(c.Request.Context(), c.Param("id"), u, req.Name, req.Text)
	if err != nil {
		return err
	}
	c.JSON(http.StatusCreated, gin.H{"message": msg})
	return nil
}

func (s *Service) raiseHand(c *gin.Context, u *auth.User) error {
	m, err := s.joined(c.Param("id"), u)
	if err != nil {
		return err
	}
	return s.showHand(c, m, u.ID)
}

func (s *Service) showHand(c *gin.Context, m Meeting, user string) error {
	var req struct {
		Device string `json:"device"`
		Raised bool   `json:"raised"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	if !deviceID.MatchString(req.Device) {
		return errBadRequest
	}
	value := "" // deletes the attribute
	if req.Raised {
		value = s.now().UTC().Format(time.RFC3339Nano) // who was first speaks first
	}
	if err := s.media.setAttribute(c.Request.Context(), m.ID, identity(user, req.Device), handAttribute, value); err != nil {
		return err
	}
	c.Status(http.StatusNoContent)
	return nil
}

var trackID = regexp.MustCompile(`^TR_[A-Za-z0-9]{1,40}$`)

func (s *Service) muteParticipant(c *gin.Context, u *auth.User) error {
	var req struct {
		Track string `json:"track"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	if !trackID.MatchString(req.Track) {
		return errBadRequest
	}
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	if err := s.media.mute(c.Request.Context(), m.ID, c.Param("who"), req.Track); err != nil {
		return err
	}
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) removeParticipant(c *gin.Context, u *auth.User) error {
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	user := userOf(c.Param("who"))
	if err := s.remove(c.Request.Context(), m, user); err != nil && !errors.Is(err, errNobody) {
		return err
	}
	s.opts.Log.Infow("Removed from a meeting", "meeting", m.ID, "user", user, "by", u.ID)
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) switchRecording(c *gin.Context, u *auth.User) error {
	var req struct {
		On bool `json:"on"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.find(c.Param("id"))
	if err != nil {
		return err
	}
	if req.On {
		err = s.startRecording(c.Request.Context(), m, u)
	} else {
		err = s.stopRecording(c.Request.Context(), m, u)
	}
	if err != nil {
		return err
	}
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) listRecordings(c *gin.Context, u *auth.User) error {
	c.JSON(http.StatusOK, gin.H{"available": s.archive != nil, "recordings": s.recordingsFor(u)})
	return nil
}

func (s *Service) removeRecording(c *gin.Context, u *auth.User) error {
	if err := s.deleteRecording(c.Param("recording"), u); err != nil {
		return err
	}
	c.Status(http.StatusNoContent)
	return nil
}

func (s *Service) linkRecording(c *gin.Context, u *auth.User) error {
	r, err := s.watched(c.Param("recording"), u)
	if err != nil {
		return err
	}
	if r.End == "" {
		return errRecording
	}
	moments := r.Moments
	if moments == nil {
		moments = []recorder.Moment{}
	}
	c.JSON(http.StatusOK, gin.H{"link": s.archive.links.Link(r.ID, s.now()), "moments": moments})
	return nil
}

func (s *Service) playRecording(c *gin.Context) {
	if s.archive == nil {
		s.fail(c, errNoRecording)
		return
	}
	id, ok := s.archive.links.ID(c.Param("link"), s.now())
	if !ok {
		s.fail(c, errNoRecording)
		return
	}
	video, err := os.Open(s.archive.video(id))
	if errors.Is(err, os.ErrNotExist) {
		err = errNoRecording
	}
	if err != nil {
		s.fail(c, err)
		return
	}
	defer video.Close()
	h := c.Writer.Header()
	h.Set("Content-Type", "video/webm")
	h.Set("X-Content-Type-Options", "nosniff")
	h.Set("Cache-Control", "private, no-store")
	h.Set("ETag", `"`+id+`"`)
	if c.Query("download") != "" {
		h.Set("Content-Disposition", "attachment")
	}
	http.ServeContent(links.Slow(c.Writer), c.Request, "", time.Time{}, video)
}

// signalingPaths is all of LiveKit's HTTP API that a browser uses.
var signalingPaths = map[string]bool{"/rtc": true, "/rtc/validate": true, "/rtc/v1": true, "/rtc/v1/validate": true}

// ProxyHandler passes browsers' signaling (a WebSocket and the check before
// it) on to LiveKit, so that LiveKit's own port, which also takes commands,
// stays inside the server. Mount it on ProxyPath + "/*path".
func (s *Service) ProxyHandler() gin.HandlerFunc {
	proxy := &httputil.ReverseProxy{
		Rewrite: func(r *httputil.ProxyRequest) {
			r.SetURL(s.media.base)
			r.Out.URL.Path = s.media.base.Path + strings.TrimPrefix(r.In.URL.Path, ProxyPath)
			r.Out.URL.RawPath = ""
			// Browsers send the query with ; and % as they please; it is passed on untouched.
			r.Out.URL.RawQuery = r.In.URL.RawQuery
			r.SetXForwarded()
		},
		ModifyResponse: func(res *http.Response) error {
			// The control plane sends its own; browsers refuse a doubled header.
			for name := range res.Header {
				if strings.HasPrefix(name, "Access-Control-") {
					res.Header.Del(name)
				}
			}
			return nil
		},
		ErrorHandler: func(w http.ResponseWriter, r *http.Request, err error) {
			if r.Context().Err() == nil {
				s.opts.Log.Warnw("Meeting server does not answer", "url", s.opts.LiveKitURL, "error", err)
			}
			w.WriteHeader(http.StatusBadGateway)
		},
	}
	return func(c *gin.Context) {
		if !signalingPaths[c.Param("path")] {
			c.AbortWithStatus(http.StatusNotFound)
			return
		}
		token := c.Query("access_token")
		if token == "" {
			token = strings.TrimPrefix(c.GetHeader("Authorization"), "Bearer ")
		}
		room, who, err := s.media.check(token)
		if err != nil {
			c.AbortWithStatus(http.StatusUnauthorized)
			return
		}
		// A token outlives being removed, and the meeting, and the account.
		m, err := s.find(room)
		if err == nil {
			err = s.mayEnter(m, userOf(who))
		}
		if err == nil {
			_, ok := s.users.Get(userOf(who))
			if !ok && !s.admitted(m.ID, userOf(who)) {
				err = errRemoved
			}
		}
		if err != nil {
			s.fail(c, err)
			return
		}
		proxy.ServeHTTP(c.Writer, c.Request)
	}
}
