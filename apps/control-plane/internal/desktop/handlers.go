package desktop

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gin-gonic/gin"
	"uzek.local/control-plane/internal/auth"
)

// RegisterRoutes mounts the API on use, a group that lets in panel users who may
// use the computer :id, and on operate, one for who runs the server; and the
// tunnel on public (its ticket is the authorization:
// a browser cannot send headers with a WebSocket).
//
//	GET  /nodes/:id/desktop          can this computer be reached, and where
//	PUT  /nodes/:id/desktop          {address}: set or, empty, forget the address
//	POST /nodes/:id/desktop/sessions {username, password, width, ...} -> ticket
//	POST /nodes/:id/desktop/release  give the screen back to the computer
//	GET  /desktop/tunnel?ticket=...  WebSocket, subprotocol "guacamole"
func (s *Service) RegisterRoutes(use, operate, public gin.IRoutes) {
	use.GET("/nodes/:id/desktop", s.getTarget)
	operate.PUT("/nodes/:id/desktop", s.setAddress)
	use.POST("/nodes/:id/desktop/sessions", s.createSession)
	use.POST("/nodes/:id/desktop/release", s.releaseScreen)
	public.GET("/desktop/tunnel", s.tunnel)
}

func fail(c *gin.Context, status int, code, msg string) {
	c.AbortWithStatusJSON(status, gin.H{"code": code, "error": msg})
}

func panelUser(c *gin.Context) string {
	v, _ := c.Get(auth.CtxClaims)
	if claims, ok := v.(*auth.Claims); ok {
		return claims.Subject
	}
	return ""
}

func (s *Service) getTarget(c *gin.Context) {
	meta, ok := s.nodes.Metadata(c.Param("id"))
	if !ok {
		fail(c, http.StatusNotFound, "node_not_found", "node not found")
		return
	}
	addrs := s.addresses(c.Param("id"), meta)
	if addrs == nil {
		addrs = []string{} // [] in JSON, not null
	}
	body := gin.H{
		"enabled":   s.Enabled(),
		"state":     meta[metaState],
		"manual":    meta[metaManual],
		"addresses": addrs,
		"reachable": "",
	}
	if s.Enabled() && len(addrs) > 0 {
		ctx, cancel := context.WithTimeout(c.Request.Context(), probeTimeout)
		defer cancel()
		body["reachable"] = firstReachable(ctx, s.dial, addrs)
	}
	c.JSON(http.StatusOK, body)
}

func (s *Service) setAddress(c *gin.Context) {
	var req struct {
		Address string `json:"address"`
	}
	if err := c.ShouldBindJSON(&req); err != nil {
		fail(c, http.StatusBadRequest, "bad_request", "address required")
		return
	}
	addr := strings.TrimSpace(req.Address)
	if addr != "" {
		var err error
		if addr, err = parseAddress(addr); err != nil {
			fail(c, http.StatusBadRequest, "bad_address", err.Error())
			return
		}
	}
	if err := s.nodes.UpdateMetadata(c.Param("id"), map[string]string{metaManual: addr}); err != nil {
		fail(c, http.StatusNotFound, "node_not_found", err.Error())
		return
	}
	s.opts.Log.Infow("Remote Desktop address set", "nodeID", c.Param("id"), "address", addr, "user", panelUser(c))
	c.JSON(http.StatusOK, gin.H{"manual": addr})
}

type sessionRequest struct {
	Username string   `json:"username"`
	Password string   `json:"password"`
	Width    int      `json:"width"`
	Height   int      `json:"height"`
	DPI      int      `json:"dpi"`
	Audio    []string `json:"audio"`
	Video    []string `json:"video"`
	Image    []string `json:"image"`
	Timezone string   `json:"timezone"`
}

func (r *sessionRequest) check() error {
	if strings.TrimSpace(r.Username) == "" || r.Password == "" {
		// Windows refuses Remote Desktop for accounts without a password.
		return errors.New("username and password required")
	}
	texts := []string{r.Username, r.Password, r.Timezone}
	for _, list := range [][]string{r.Audio, r.Video, r.Image} {
		if len(list) > 16 {
			return errors.New("too many media types")
		}
		texts = append(texts, list...)
	}
	for _, t := range texts {
		if len(t) > 512 || !utf8.ValidString(t) || strings.ContainsRune(t, 0) {
			return errors.New("field too long or not text")
		}
	}
	r.Width = clampOr(r.Width, 200, 8192, 1280)
	r.Height = clampOr(r.Height, 200, 8192, 720)
	r.DPI = clampOr(r.DPI, 96, 480, 96)
	return nil
}

func clampOr(v, lo, hi, def int) int {
	if v == 0 {
		return def
	}
	return max(lo, min(hi, v))
}

func (s *Service) createSession(c *gin.Context) {
	if !s.Enabled() {
		fail(c, http.StatusServiceUnavailable, "disabled", "the private mode is off: the control plane has no guacd (UZEK_GUACD_ADDR)")
		return
	}
	nodeID := c.Param("id")
	meta, ok := s.nodes.Metadata(nodeID)
	if !ok {
		fail(c, http.StatusNotFound, "node_not_found", "node not found")
		return
	}
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, 32*1024)
	var req sessionRequest
	if err := c.ShouldBindJSON(&req); err != nil {
		// Not err itself: it may quote the body, which holds a password.
		fail(c, http.StatusBadRequest, "bad_request", "malformed request")
		return
	}
	if err := req.check(); err != nil {
		fail(c, http.StatusBadRequest, "bad_request", err.Error())
		return
	}
	addrs := s.addresses(c.Param("id"), meta)
	if len(addrs) == 0 {
		code := "no_address"
		if meta[metaState] == StateUnsupported {
			code = "unsupported"
		}
		fail(c, http.StatusConflict, code, "no Remote Desktop address is known for this computer")
		return
	}
	ctx, cancel := context.WithTimeout(c.Request.Context(), probeTimeout)
	defer cancel()
	addr := firstReachable(ctx, s.dial, addrs)
	if addr == "" {
		code := "unreachable"
		if st := meta[metaState]; meta[metaManual] == "" && (st == StateOff || st == StateUnsupported) {
			code = st
		}
		fail(c, http.StatusBadGateway, code, fmt.Sprintf("Remote Desktop does not answer at %s", strings.Join(addrs, ", ")))
		return
	}
	user, domain := splitUsername(req.Username)
	id, err := s.addTicket(ticket{
		nodeID:  nodeID,
		user:    panelUser(c),
		address: addr,
		login:   login{Username: user, Password: req.Password, Domain: domain},
		info: clientInfo{
			Width: req.Width, Height: req.Height, DPI: req.DPI,
			Audio: req.Audio, Video: req.Video, Image: req.Image, Timezone: req.Timezone,
		},
	})
	if err != nil {
		fail(c, http.StatusServiceUnavailable, "busy", err.Error())
		return
	}
	c.Header("Cache-Control", "no-store")
	c.JSON(http.StatusCreated, gin.H{"ticket": id, "expires_in": int(ticketTTL / time.Second), "address": addr})
}

func (s *Service) releaseScreen(c *gin.Context) {
	nodeID := c.Param("id")
	// Leaves the computer unlocked, so only who proved to know the Windows
	// password may ask for it. The agent checks its side too.
	if !s.hasSession(nodeID, panelUser(c)) {
		fail(c, http.StatusConflict, "no_session", "you have no private session on this computer")
		return
	}
	err := s.release(c.Request.Context(), nodeID)
	switch {
	case err == nil:
		s.opts.Log.Infow("Screen given back to the computer", "nodeID", nodeID, "user", panelUser(c))
		c.JSON(http.StatusOK, gin.H{"status": "released"})
	case errors.Is(err, errAgentOffline):
		fail(c, http.StatusConflict, "agent_offline", err.Error())
	case errors.Is(err, errAgentNoAnswer):
		fail(c, http.StatusGatewayTimeout, "agent_timeout", err.Error())
	default:
		fail(c, http.StatusBadGateway, "agent_error", err.Error())
	}
}
