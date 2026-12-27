package mesh

import (
	"crypto/subtle"
	"errors"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
)

// HandlerOptions configures the mesh HTTP API.
type HandlerOptions struct {
	Store   *Store
	AuthMgr *auth.Manager
	Log     *zap.SugaredLogger
	// PollTimeout is how long a poll waits for a change. It must stay
	// below the HTTP server's write timeout.
	PollTimeout time.Duration
	// DERPVerifyKey authenticates DERP servers on /mesh/derp/verify; empty
	// disables that endpoint.
	DERPVerifyKey string
	// Disabled, when set, refuses mesh logins and polls with this reason
	// (for example: no enrollment key, so anyone could join the mesh).
	Disabled string
	// Reports keeps the nodes' path reports; nil creates one.
	Reports *Reports
	// OnLogin, when set, is told the operating system a node logged in with.
	OnLogin func(nodeID, os string)
	// Visible says which nodes a panel user sees; nil: all of them.
	Visible func(c *gin.Context, nodeID string) bool
	// Manage lets through who may approve the node :id; nil: every panel user.
	Manage gin.HandlerFunc
}

const maxBody = 64 << 10

// RegisterRoutes mounts the mesh API on g (the /api/v1 group, without
// authentication middleware):
//
//	POST /mesh/login         node token: keys, endpoints -> network map
//	POST /mesh/poll          node token: long poll for a newer map
//	POST /mesh/derp/verify   DERP servers (verify key)
//	GET  /mesh/nodes         panel users: the mesh state of the nodes they see
//	POST /mesh/nodes/:id/approve  who manages it: let a node into the mesh
//	POST /mesh/nodes/:id/revoke   who manages it: take the approval back
//	POST /mesh/status        node token: path report (report.go)
//	GET  /mesh/paths         panel users: paths of the nodes they see (report.go)
func RegisterRoutes(g *gin.RouterGroup, o HandlerOptions) {
	if o.PollTimeout <= 0 {
		o.PollTimeout = 20 * time.Second
	}
	// The HTTP server's write timeout is 30 s.
	o.PollTimeout = min(o.PollTimeout, 25*time.Second)
	if o.Visible == nil {
		o.Visible = func(*gin.Context, string) bool { return true }
	}
	if o.Manage == nil {
		o.Manage = func(*gin.Context) {}
	}
	nodes := g.Group("/mesh", o.AuthMgr.GinMiddleware(), auth.RequireKind(auth.KindNode))
	nodes.POST("/login", loginHandler(o))
	nodes.POST("/poll", pollHandler(o))

	g.POST("/mesh/derp/verify", verifyHandler(o))

	users := g.Group("/mesh", o.AuthMgr.GinMiddleware(), auth.RequireKind(auth.KindUser))
	users.GET("/nodes", func(c *gin.Context) {
		list := slices.DeleteFunc(o.Store.List(), func(n NodeStatus) bool { return !o.Visible(c, n.NodeID) })
		c.JSON(http.StatusOK, gin.H{"nodes": list, "require_approval": o.Store.RequiresApproval()})
	})
	users.POST("/nodes/:id/approve", o.Manage, approvalHandler(o, true))
	users.POST("/nodes/:id/revoke", o.Manage, approvalHandler(o, false))
	registerReportRoutes(g, o)
}

func userEmail(c *gin.Context) string {
	v, _ := c.Get(auth.CtxClaims)
	if claims, ok := v.(*auth.Claims); ok {
		return claims.Email
	}
	return ""
}

// approvalHandler approves a node (approve) or takes its approval back.
func approvalHandler(o HandlerOptions, approve bool) gin.HandlerFunc {
	return func(c *gin.Context) {
		id, by := c.Param("id"), userEmail(c)
		var err error
		if approve {
			err = o.Store.Approve(id, by)
		} else {
			err = o.Store.Revoke(id)
		}
		if errors.Is(err, ErrNodeUnknown) {
			// Not 401: the panel would take that for its own session.
			c.JSON(http.StatusNotFound, gin.H{"error": "node is not registered", "code": "node_unknown"})
			return
		}
		if err != nil {
			writeError(c, err)
			return
		}
		if approve {
			o.Log.Infow("Mesh node approved", "node_id", id, "by", by)
		} else {
			o.Log.Infow("Mesh node approval revoked", "node_id", id, "by", by)
		}
		for _, n := range o.Store.List() {
			if n.NodeID == id {
				c.JSON(http.StatusOK, n)
				return
			}
		}
		c.JSON(http.StatusOK, gin.H{"node_id": id, "approved": approve})
	}
}

func nodeID(c *gin.Context) string {
	v, _ := c.Get(auth.CtxClaims)
	if claims, ok := v.(*auth.Claims); ok {
		return claims.NodeID
	}
	return ""
}

// writeError maps store errors to responses with a machine-readable code
// that meshd acts on.
func writeError(c *gin.Context, err error) {
	status, code := http.StatusInternalServerError, "internal"
	switch {
	case errors.Is(err, ErrBadRequest):
		status, code = http.StatusBadRequest, "bad_request"
	case errors.Is(err, ErrNodeUnknown):
		status, code = http.StatusUnauthorized, "node_unknown"
	case errors.Is(err, ErrNotInMesh):
		status, code = http.StatusNotFound, "not_in_mesh"
	case errors.Is(err, ErrNotApproved):
		status, code = http.StatusForbidden, "not_approved"
	case errors.Is(err, ErrNotLoggedIn):
		status, code = http.StatusPreconditionFailed, "login_required"
	case errors.Is(err, ErrKeyInUse):
		status, code = http.StatusConflict, "key_in_use"
	case errors.Is(err, ErrKeyExpired):
		status, code = http.StatusConflict, "key_expired"
	case errors.Is(err, ErrDiscoInUse):
		status, code = http.StatusConflict, "disco_key_in_use"
	case errors.Is(err, ErrRateLimited):
		status, code = http.StatusTooManyRequests, "rate_limited"
	case errors.Is(err, ErrMeshDisabled):
		status, code = http.StatusForbidden, "mesh_disabled"
	case errors.Is(err, ErrPoolExhausted):
		status, code = http.StatusServiceUnavailable, "pool_exhausted"
	}
	c.JSON(status, gin.H{"error": err.Error(), "code": code})
}

func bindJSON(c *gin.Context, v any) bool {
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, maxBody)
	if err := c.ShouldBindJSON(v); err != nil {
		c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
		return false
	}
	return true
}

// admit refuses requests while the mesh is disabled or the node sends too
// many.
func admit(c *gin.Context, o HandlerOptions, id string) bool {
	if o.Disabled != "" {
		c.JSON(http.StatusForbidden, gin.H{"error": ErrMeshDisabled.Error() + ": " + o.Disabled, "code": "mesh_disabled"})
		return false
	}
	if !o.Store.Allow(id) {
		writeError(c, ErrRateLimited)
		return false
	}
	return true
}

func loginHandler(o HandlerOptions) gin.HandlerFunc {
	return func(c *gin.Context) {
		id := nodeID(c)
		if !admit(c, o, id) {
			return
		}
		var req LoginRequest
		if !bindJSON(c, &req) {
			return
		}
		nm, err := o.Store.Login(id, req)
		if err != nil {
			if !errors.Is(err, ErrBadRequest) {
				o.Log.Warnw("Mesh login refused", "node_id", id, "error", err)
			}
			writeError(c, err)
			return
		}
		if o.OnLogin != nil {
			o.OnLogin(id, req.OS)
		}
		if nm.Self.PendingApproval {
			o.Log.Infow("Mesh login, waiting for approval in the panel", "node_id", id, "addresses", nm.Self.Addresses)
		} else {
			o.Log.Infow("Mesh login", "node_id", id, "addresses", nm.Self.Addresses, "peers", len(nm.Peers))
		}
		c.JSON(http.StatusOK, nm)
	}
}

func pollHandler(o HandlerOptions) gin.HandlerFunc {
	return func(c *gin.Context) {
		id := nodeID(c)
		if !admit(c, o, id) {
			return
		}
		var req PollRequest
		if !bindJSON(c, &req) {
			return
		}
		nm, err := o.Store.Poll(c.Request.Context(), id, req, o.PollTimeout)
		if err != nil {
			if c.Request.Context().Err() != nil {
				return // client went away
			}
			writeError(c, err)
			return
		}
		c.JSON(http.StatusOK, nm)
	}
}

func verifyHandler(o HandlerOptions) gin.HandlerFunc {
	return func(c *gin.Context) {
		if o.DERPVerifyKey == "" {
			c.JSON(http.StatusNotFound, gin.H{"error": "DERP verification is not enabled (set UZEK_DERP_VERIFY_KEY)"})
			return
		}
		got, _ := strings.CutPrefix(c.GetHeader("Authorization"), "Bearer ")
		if subtle.ConstantTimeCompare([]byte(got), []byte(o.DERPVerifyKey)) != 1 {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid verify key"})
			return
		}
		var req VerifyRequest
		if !bindJSON(c, &req) {
			return
		}
		c.JSON(http.StatusOK, o.Store.Verify(req.NodeKey))
	}
}
