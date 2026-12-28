package push

import (
	"encoding/base64"
	"errors"
	"net/http"
	"strings"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
)

// trialAfter leaves time to lock the phone. A variable for the tests.
var trialAfter = 5 * time.Second

// RegisterRoutes mounts the API on g, which has to let in KindUser and
// KindMeeting tokens only. The panel learns the server's key with its
// conversations (internal/chat); without one it asks for nothing here.
//
//	PUT    /push/device             {subscription: {endpoint, keys: {p256dh, auth}}, text} -> {id}
//	DELETE /push/devices/:id
//	POST   /push/devices/:id/try    sends a notification in five seconds, then tells what became of it
func (s *Service) RegisterRoutes(g gin.IRoutes) {
	if s == nil {
		return
	}
	g.PUT("/push/device", s.setDevice)
	g.DELETE("/push/devices/:id", func(c *gin.Context) {
		if err := s.remove(c.GetString(auth.CtxUserID), c.Param("id")); err != nil {
			s.fail(c, err)
			return
		}
		c.Status(http.StatusNoContent)
	})
	g.POST("/push/devices/:id/try", s.try)
}

var statuses = []struct {
	err    error
	status int
	code   string
}{
	{errBadDevice, http.StatusBadRequest, "bad_request"},
	{errNoService, http.StatusBadRequest, "unknown_service"},
	{errNoDevice, http.StatusNotFound, "no_device"},
	{errOften, http.StatusTooManyRequests, "too_often"},
	{errUnanswered, http.StatusBadGateway, "push_unreachable"},
}

func (s *Service) fail(c *gin.Context, err error) {
	var refused *refusal
	if errors.As(err, &refused) {
		code := "push_refused"
		if refused.gone() {
			code = "no_device"
		}
		c.AbortWithStatusJSON(http.StatusBadGateway, gin.H{"code": code, "error": refused.Error()})
		return
	}
	for _, e := range statuses {
		if errors.Is(err, e.err) {
			c.AbortWithStatusJSON(e.status, gin.H{"code": e.code, "error": err.Error()})
			return
		}
	}
	s.log.Errorw("Notification request failed", "path", c.FullPath(), "error", err)
	c.AbortWithStatusJSON(http.StatusInternalServerError, gin.H{"code": "internal", "error": "internal error"})
}

func (s *Service) setDevice(c *gin.Context) {
	var req struct {
		Subscription struct {
			Endpoint string `json:"endpoint"`
			Keys     struct {
				P256dh string `json:"p256dh"`
				Auth   string `json:"auth"`
			} `json:"keys"`
		} `json:"subscription"`
		Text bool `json:"text"`
	}
	if c.ShouldBindJSON(&req) != nil {
		s.fail(c, errBadDevice)
		return
	}
	key, err := decode(req.Subscription.Keys.P256dh)
	secret, err2 := decode(req.Subscription.Keys.Auth)
	if err != nil || err2 != nil {
		s.fail(c, errBadDevice)
		return
	}
	d, err := s.add(c.GetString(auth.CtxUserID), req.Subscription.Endpoint, key, secret, req.Text)
	if err != nil {
		s.fail(c, err)
		return
	}
	c.JSON(http.StatusOK, gin.H{"id": d.ID})
}

func decode(s string) ([]byte, error) {
	return base64.RawURLEncoding.DecodeString(strings.TrimRight(s, "="))
}

func (s *Service) try(c *gin.Context) {
	user := c.GetString(auth.CtxUserID)
	mine := func() (Device, bool) {
		s.mu.Lock()
		defer s.mu.Unlock()
		d, ok := s.devices[c.Param("id")]
		return d, ok && d.User == user
	}
	if _, ok := mine(); !ok {
		s.fail(c, errNoDevice)
		return
	}
	if !s.trials.Take(user) {
		s.fail(c, errOften)
		return
	}
	// Whoever asked may be gone by then: a locked phone drops the request.
	time.Sleep(trialAfter)
	d, ok := mine()
	if !ok {
		s.fail(c, errNoDevice)
		return
	}
	err := s.post(d, Notice{Tag: "trial", Title: "Uzak Ekran", Body: "Bildirimler bu cihazda çalışıyor.", Path: "/", For: time.Minute})
	if err != nil {
		s.log.Warnw("Trial notification not sent", "device", d.ID, "user", user, "error", err)
		s.fail(c, err)
		return
	}
	c.Status(http.StatusNoContent)
}
