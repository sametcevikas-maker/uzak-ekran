// Package ice tells the panel which STUN and TURN servers its connection to a
// computer may use (ADR-019). The two talk to each other directly whenever they
// can; the TURN server (coturn) passes the picture on when no direct way opens.
package ice

import (
	"crypto/hmac"
	"crypto/sha1"
	"encoding/base64"
	"fmt"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
)

// credentialTTL is how long a panel may open relays with the credentials it
// was given. coturn looks at it when a relay opens, so a session that is
// already running outlives it.
const credentialTTL = 12 * time.Hour

// Server is one entry of a browser's RTCConfiguration.iceServers.
type Server struct {
	URLs       []string `json:"urls"`
	Username   string   `json:"username,omitempty"`
	Credential string   `json:"credential,omitempty"`
}

// Servers returns what an account may use from now on. The credentials are the
// ones coturn's use-auth-secret works out itself from the same secret, so it
// needs no list of accounts.
func Servers(cfg config.ICEConfig, userID string, now time.Time) []Server {
	servers := []Server{}
	if len(cfg.STUNURLs) > 0 {
		servers = append(servers, Server{URLs: cfg.STUNURLs})
	}
	if len(cfg.TURNURLs) > 0 {
		username := fmt.Sprintf("%d:%s", now.Add(credentialTTL).Unix(), userID)
		mac := hmac.New(sha1.New, []byte(cfg.TURNSecret))
		mac.Write([]byte(username))
		servers = append(servers, Server{
			URLs:       cfg.TURNURLs,
			Username:   username,
			Credential: base64.StdEncoding.EncodeToString(mac.Sum(nil)),
		})
	}
	return servers
}

// RegisterRoutes adds GET /ice-servers to a group for signed-in panel users.
func RegisterRoutes(users gin.IRoutes, cfg config.ICEConfig) {
	users.GET("/ice-servers", func(c *gin.Context) {
		v, _ := c.Get(auth.CtxClaims)
		claims, ok := v.(*auth.Claims)
		if !ok {
			c.AbortWithStatus(http.StatusUnauthorized)
			return
		}
		c.Header("Cache-Control", "no-store")
		c.JSON(http.StatusOK, gin.H{
			"iceServers": Servers(cfg, claims.Subject, time.Now()),
			"expiresIn":  int(credentialTTL.Seconds()),
		})
	})
}
