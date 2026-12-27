package node

import (
	"errors"
	"net/http"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
	"uzek.local/control-plane/internal/auth"
)

// nodeJSON is a node as the API shows it.
type nodeJSON struct {
	*Node
	Company  string    `json:"company"`
	SignedIn *SignedIn `json:"signed_in,omitempty"`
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

// ListNodesHandler serves GET /api/v1/nodes: the nodes the caller may use.
func ListNodesHandler(registry *Registry, visible func(c *gin.Context, nodeID string) bool, signedIn SignedInFunc) gin.HandlerFunc {
	return func(c *gin.Context) {
		nodes := registry.List()
		if c.Query("online_only") == "true" {
			nodes = registry.ListOnline()
		}
		out := []nodeJSON{}
		for _, n := range nodes {
			if visible(c, n.ID) {
				out = append(out, nodeJSON{n, registry.companies.OfNode(n.PublicKey), signedIn(c, n.ID)})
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
		c.JSON(http.StatusOK, nodeJSON{node, registry.companies.OfNode(node.PublicKey), signedIn(c, id)})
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
