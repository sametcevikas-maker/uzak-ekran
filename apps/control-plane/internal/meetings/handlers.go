package meetings

import (
	"errors"
	"net/http"
	"net/http/httputil"
	"regexp"
	"strings"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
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
	{errNotHost, http.StatusForbidden, "not_host"},
	{errNotJoined, http.StatusForbidden, "not_joined"},
	{errGuest, http.StatusForbidden, "guest"},
	{errBadRequest, http.StatusBadRequest, "bad_request"},
	{errNobody, http.StatusNotFound, "not_in_meeting"},
	{errMedia, http.StatusServiceUnavailable, "media_down"},
}

// RegisterRoutes mounts the API on g, which has to let in KindUser and
// KindMeeting tokens only. s may be nil: the panel then learns that there are
// no meetings on this server.
//
//	GET    /meetings                          {available, can_create, secure_url, media, meetings}
//	POST   /meetings                          {title, starts_at?, invited: [user id]}
//	GET    /meetings/people                   who can be invited
//	GET    /meetings/:id                      what somebody with the link sees first
//	DELETE /meetings/:id                      host: also deletes the chat
//	POST   /meetings/:id/join                 {name, device} -> {token, identity}
//	POST   /meetings/:id/end                  host
//	GET    /meetings/:id/messages
//	POST   /meetings/:id/messages             {name, text}
//	PUT    /meetings/:id/hand                 {device, raised}
//	POST   /meetings/:id/participants/:who/mute  {track}: host
//	DELETE /meetings/:id/participants/:who    host
func (s *Service) RegisterRoutes(g gin.IRoutes) {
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
	g.POST("/meetings/:id/end", s.as(s.endMeeting))
	g.GET("/meetings/:id/messages", s.as(s.listMessages))
	g.POST("/meetings/:id/messages", s.as(s.addMessage))
	g.PUT("/meetings/:id/hand", s.as(s.raiseHand))
	g.POST("/meetings/:id/participants/:who/mute", s.as(s.muteParticipant))
	g.DELETE("/meetings/:id/participants/:who", s.as(s.removeParticipant))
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
	mine, err := s.store.MeetingsOf(u.ID, listLimit)
	if err != nil {
		return err
	}
	rooms, mediaErr := s.live(c.Request.Context())
	out := make([]view, 0, len(mine))
	for _, m := range mine {
		if _, isCall, _ := s.callOf(m.ID, u.ID); !isCall { // calls are in the chat
			out = append(out, viewOf(m, u, rooms))
		}
	}
	c.JSON(http.StatusOK, gin.H{
		"available": true, "media": mediaErr == nil, "can_create": u.Role != auth.RoleMeeting,
		"name": u.DisplayName(), "secure_url": s.opts.SecureURL, "meetings": out,
	})
	return nil
}

func (s *Service) createMeeting(c *gin.Context, u *auth.User) error {
	var req struct {
		Title    string    `json:"title"`
		StartsAt time.Time `json:"starts_at"`
		Invited  []string  `json:"invited"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.create(u, req.Title, req.StartsAt, req.Invited)
	if err != nil {
		return err
	}
	s.opts.Log.Infow("Meeting created", "meeting", m.ID, "by", u.ID, "invited", len(req.Invited))
	c.JSON(http.StatusCreated, gin.H{"meeting": viewOf(m, u, nil)})
	return nil
}

func (s *Service) listPeople(c *gin.Context, u *auth.User) error {
	if u.Role == auth.RoleMeeting {
		return errGuest
	}
	c.JSON(http.StatusOK, gin.H{"people": s.people(u.ID)})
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
	view := viewOf(m, u, rooms)
	view.ChatID = chat
	c.JSON(http.StatusOK, gin.H{"meeting": view, "name": u.DisplayName(), "secure_url": s.opts.SecureURL})
	return nil
}

func (s *Service) deleteMeeting(c *gin.Context, u *auth.User) error {
	m, err := s.hosted(c.Param("id"), u)
	if err != nil {
		return err
	}
	if err := s.store.DeleteMeeting(m.ID); err != nil {
		return err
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
	var req struct {
		Device string `json:"device"`
		Raised bool   `json:"raised"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.joined(c.Param("id"), u)
	if err != nil {
		return err
	}
	if !deviceID.MatchString(req.Device) {
		return errBadRequest
	}
	value := "" // deletes the attribute
	if req.Raised {
		value = s.now().UTC().Format(time.RFC3339Nano) // who was first speaks first
	}
	if err := s.media.setAttribute(c.Request.Context(), m.ID, identity(u.ID, req.Device), handAttribute, value); err != nil {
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
			if _, ok := s.users.Get(userOf(who)); !ok {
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
