package node

import (
	"errors"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
	"uzek.local/control-plane/internal/auth"
)

// nodeJSON is a node as the API shows it.
type nodeJSON struct {
	*Node
	Company string `json:"company"`
	Listed
	SignedIn *SignedIn `json:"signed_in,omitempty"`
}

// Listed is what the list of nodes says about one besides the node itself.
type Listed struct {
	// Number is what others ask for permission with (internal/sharing).
	Number string `json:"number,omitempty"`
	// Shared is set for a node of another company.
	Shared *Shared `json:"shared,omitempty"`
}

// Shared says by whose permission somebody sees a node of another company.
type Shared struct {
	Owner     string     `json:"owner"`
	ExpiresAt *time.Time `json:"expires_at,omitempty"`
}

// outline is what somebody from another company sees of a node: enough to
// recognize it and connect.
func (n *Node) outline() *Node {
	return &Node{
		ID: n.ID, Name: n.Name, Hostname: n.Hostname, OS: n.OS, Version: n.Version, Online: n.Online, LastSeen: n.LastSeen,
		Endpoints: []string{}, Tags: []string{}, Capabilities: []string{}, Metadata: map[string]string{},
	}
}

// SignedIn is the panel account that is signed in in the program's window on a
// computer. It is only shown; it gives nobody any rights.
type SignedIn struct {
	Email string `json:"email"`
	// Name is empty for an account that has none.
	Name string `json:"name,omitempty"`
}

// SignedInFunc returns what the caller of a request may know of who is signed
// in on a computer, nil for nothing.
type SignedInFunc func(c *gin.Context, nodeID string) *SignedIn

// ListNodesHandler serves GET /api/v1/nodes: the nodes listed returns for the
// caller, by ID.
func ListNodesHandler(registry *Registry, listed func(c *gin.Context, nodes []*Node) map[string]Listed, signedIn SignedInFunc) gin.HandlerFunc {
	return func(c *gin.Context) {
		nodes := registry.List()
		if c.Query("online_only") == "true" {
			nodes = registry.ListOnline()
		}
		out, seen := []nodeJSON{}, listed(c, nodes)
		for _, n := range nodes {
			l, ok := seen[n.ID]
			switch {
			case !ok:
			case l.Shared != nil:
				out = append(out, nodeJSON{Node: n.outline(), Listed: l})
			default:
				out = append(out, nodeJSON{n, registry.companies.OfNode(n.PublicKey), l, signedIn(c, n.ID)})
			}
		}
		c.JSON(http.StatusOK, gin.H{"nodes": out})
	}
}

func RegisterNodeHandler(registry *Registry, authMgr *auth.Manager) gin.HandlerFunc {
	return func(c *gin.Context) {
		// In a real implementation, this would parse the request body
		// and register the node
		c.JSON(http.StatusNotImplemented, gin.H{"error": "not implemented"})
	}
}

func GetNodeHandler(registry *Registry, signedIn SignedInFunc) gin.HandlerFunc {
	return func(c *gin.Context) {
		id := c.Param("id")
		node, ok := registry.Get(id)
		if !ok {
			c.JSON(http.StatusNotFound, gin.H{"error": "node not found"})
			return
		}
		c.JSON(http.StatusOK, nodeJSON{Node: node, Company: registry.companies.OfNode(node.PublicKey), SignedIn: signedIn(c, id)})
	}
}

// DeleteNodeHandler serves DELETE /api/v1/nodes/:id. The node is also blocked
// from enrolling again (see block.go).
func DeleteNodeHandler(registry *Registry, authMgr *auth.Manager) gin.HandlerFunc {
	return func(c *gin.Context) {
		err := registry.Delete(c.Param("id"), userEmail(c))
		if errors.Is(err, ErrNodeNotFound) {
			c.JSON(http.StatusNotFound, gin.H{"error": "node not found"})
			return
		}
		if err != nil {
			registry.log.Errorw("Deleting a node failed", "id", c.Param("id"), "error", err)
			c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
			return
		}
		c.JSON(http.StatusOK, gin.H{"status": "deleted"})
	}
}

func WebSocketHandler(registry *Registry, authMgr *auth.Manager, log *zap.SugaredLogger) gin.HandlerFunc {
	return func(c *gin.Context) {
		// Authenticate via query param token
		token := c.Query("token")
		if token == "" {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "missing token"})
			return
		}

		claims, err := authMgr.ValidateToken(token)
		if err != nil {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid token"})
			return
		}

		nodeID := claims.NodeID
		_, ok := registry.Get(nodeID)
		if !ok {
			c.JSON(http.StatusNotFound, gin.H{"error": "node not found"})
			return
		}

		// WebSocket upgrade would be handled by the main.go
		// This is just a placeholder for the handler signature
		c.JSON(http.StatusNotImplemented, gin.H{"error": "websocket handler not implemented here"})
	}
}

// SetTagsHandler serves PUT /api/v1/nodes/:id/tags {"tags": ["server"]}.
func SetTagsHandler(registry *Registry) gin.HandlerFunc {
	return func(c *gin.Context) {
		var req struct {
			Tags []string `json:"tags"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "tags list required"})
			return
		}
		if err := registry.SetTags(c.Param("id"), req.Tags); err != nil {
			status := http.StatusNotFound
			if errors.Is(err, ErrBadTag) {
				status = http.StatusBadRequest
			}
			c.JSON(status, gin.H{"error": err.Error()})
			return
		}
		tags, _ := registry.Tags(c.Param("id"))
		c.JSON(http.StatusOK, gin.H{"tags": tags})
	}
}
