package node

import (
	"net/http"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/derp"
	"uzek.local/control-plane/internal/policy"
)

// MeshRegisterRequest is the HTTP request for mesh VPN registration
type MeshRegisterRequest struct {
	NodeID       string   `json:"node_id" binding:"required"`
	PublicKey    string   `json:"public_key" binding:"required"`
	Hostname     string   `json:"hostname"`
	Endpoints    []string `json:"endpoints"`
	MeshVPN      bool     `json:"mesh_vpn"`
	NetworkCIDR  string   `json:"network_cidr"`
	RequestedIP  string   `json:"requested_ip"`
}

// MeshRegisterResponse is the HTTP response for mesh VPN registration
type MeshRegisterResponse struct {
	NodeID      string            `json:"node_id"`
	AssignedIP  string            `json:"assigned_ip"`
	Network     string            `json:"network"`
	Peers       []*MeshPeerInfo   `json:"peers"`
	DERPMap     *derp.Map         `json:"derp_map"`
	DERPRegion  string            `json:"derp_region"`
	KeyRotation *KeyRotationInfo  `json:"key_rotation"`
}

// MeshPeerInfo represents a peer in the mesh VPN
type MeshPeerInfo struct {
	NodeID      string   `json:"node_id"`
	PublicKey   string   `json:"public_key"`
	Endpoints   []string `json:"endpoints"`
	AllowedIPs  []string `json:"allowed_ips"`
	DERPRegion  string   `json:"derp_region"`
	DERPNodeID  string   `json:"derp_node_id"`
	IsOnline    bool     `json:"is_online"`
	LastSeen    string   `json:"last_seen"`
	Tags        []string `json:"tags"`
}

// MeshPeersResponse is the HTTP response for peer discovery
type MeshPeersResponse struct {
	Peers []*MeshPeerInfo `json:"peers"`
}

// KeyRotationInfo contains key rotation configuration
type KeyRotationInfo struct {
	IntervalHours   int    `json:"interval_hours"`
	NextRotation    string `json:"next_rotation"`
	CurrentKeyIndex int    `json:"current_key_index"`
}

// MeshHandlerConfig holds configuration for mesh VPN handlers
type MeshHandlerConfig struct {
	Registry     *Registry
	DERPMap      *derp.MapManager
	PolicyEngine *policy.Engine
	AuthMgr      *auth.Manager
	Log          *zap.SugaredLogger
	Config       *config.Config
}

// RegisterMeshRoutes registers the mesh VPN HTTP endpoints
func RegisterMeshRoutes(g *gin.RouterGroup, cfg *MeshHandlerConfig) {
	// Mesh VPN registration - requires valid node token
	mesh := g.Group("/mesh")
	mesh.Use(cfg.AuthMgr.GinMiddleware())
	mesh.Use(auth.RequireKind(auth.KindNode))
	{
		mesh.POST("/register", meshRegisterHandler(cfg))
		mesh.GET("/peers", meshPeersHandler(cfg))
		mesh.GET("/derp-map", meshDerpMapHandler(cfg))
		mesh.GET("/key-rotation", meshKeyRotationHandler(cfg))
	}
}

// meshRegisterHandler handles mesh VPN node registration
func meshRegisterHandler(cfg *MeshHandlerConfig) gin.HandlerFunc {
	return func(c *gin.Context) {
		var req MeshRegisterRequest
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": err.Error()})
			return
		}

		// Get node ID from token claims
		claimsVal, _ := c.Get(auth.CtxClaims)
		claims := claimsVal.(*auth.Claims)
		nodeID := claims.NodeID

		// Verify the node_id matches the token
		if req.NodeID != nodeID {
			c.JSON(http.StatusForbidden, gin.H{"error": "node_id mismatch"})
			return
		}

		cfg.Log.Infow("Mesh VPN registration", "node_id", nodeID)

		// Get or create node in registry
		node, ok := cfg.Registry.Get(nodeID)
		if !ok {
			// Auto-register if not exists (for backward compatibility)
			var err error
			node, err = cfg.Registry.RegisterSimple(nodeID, req.PublicKey, req.Hostname)
			if err != nil {
				cfg.Log.Errorw("Failed to register node", "error", err)
				c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to register node"})
				return
			}
		}

		// Update node with mesh VPN info
		node.Endpoints = req.Endpoints
		if req.NetworkCIDR != "" {
			node.Metadata["mesh_network_cidr"] = req.NetworkCIDR
		}

		// Assign mesh IP if not already assigned
		assignedIP := assignMeshIP(cfg, node, req.RequestedIP)

		// Get peers this node can communicate with (based on ACL)
		peers := getMeshPeers(cfg, node)

		// Get DERP map
		derpMap := cfg.DERPMap.GetMap()

		// Get node's DERP region
		derpRegion := node.DERPRegion
		if derpRegion == "" {
			derpRegion = derpMap.DefaultRegion
		}

		// Build response
		resp := &MeshRegisterResponse{
			NodeID:     nodeID,
			AssignedIP: assignedIP,
			Network:    req.NetworkCIDR,
			Peers:      peers,
			DERPMap:    derpMap,
			DERPRegion: derpRegion,
			KeyRotation: &KeyRotationInfo{
				IntervalHours:   24, // Default 24 hours
				NextRotation:    "2026-01-01T00:00:00Z", // Placeholder
				CurrentKeyIndex: 0,
			},
		}

		c.JSON(http.StatusOK, resp)
	}
}

// meshPeersHandler handles peer discovery for mesh VPN
func meshPeersHandler(cfg *MeshHandlerConfig) gin.HandlerFunc {
	return func(c *gin.Context) {
		claimsVal, _ := c.Get(auth.CtxClaims)
		claims := claimsVal.(*auth.Claims)
		nodeID := claims.NodeID

		node, ok := cfg.Registry.Get(nodeID)
		if !ok {
			c.JSON(http.StatusNotFound, gin.H{"error": "node not found"})
			return
		}

		peers := getMeshPeers(cfg, node)

		c.JSON(http.StatusOK, MeshPeersResponse{Peers: peers})
	}
}

// meshDerpMapHandler returns the DERP map for mesh VPN
func meshDerpMapHandler(cfg *MeshHandlerConfig) gin.HandlerFunc {
	return func(c *gin.Context) {
		derpMap := cfg.DERPMap.GetMap()
		c.JSON(http.StatusOK, derpMap)
	}
}

// meshKeyRotationHandler returns key rotation information
func meshKeyRotationHandler(cfg *MeshHandlerConfig) gin.HandlerFunc {
	return func(c *gin.Context) {
		// In a real implementation, this would return actual key rotation state
		c.JSON(http.StatusOK, KeyRotationInfo{
			IntervalHours:   24,
			NextRotation:    "2026-01-01T00:00:00Z",
			CurrentKeyIndex: 0,
		})
	}
}

// assignMeshIP assigns a mesh VPN IP address to a node
func assignMeshIP(cfg *MeshHandlerConfig, node *Node, requestedIP string) string {
	// If node already has an IP in metadata, return it
	if ip, ok := node.Metadata["mesh_ip"]; ok && ip != "" {
		return ip
	}

	// If requested IP is provided and valid, use it
	if requestedIP != "" {
		// TODO: Validate requested IP is in network CIDR and not taken
		node.Metadata["mesh_ip"] = requestedIP
		return requestedIP
	}

	// Auto-assign from 100.64.0.0/10 (CGNAT range)
	// Use a simple hash-based assignment for deterministic IP allocation
	hash := 0
	for _, b := range node.PublicKey {
		hash = hash*31 + int(b)
	}
	octet3 := (hash >> 8) & 0xFF
	octet4 := hash & 0xFF

	// Use 100.64.x.y format (x and y from hash)
	assignedIP := "100.64." + itoa(octet3) + "." + itoa(octet4)

	// Store in metadata
	node.Metadata["mesh_ip"] = assignedIP
	return assignedIP
}

// itoa converts an integer to string (avoiding strconv import for simple case)
func itoa(i int) string {
	if i == 0 {
		return "0"
	}
	var buf [10]byte
	n := 0
	for i > 0 {
		buf[n] = byte('0' + i%10)
		i /= 10
		n++
	}
	// Reverse
	for j := 0; j < n/2; j++ {
		buf[j], buf[n-1-j] = buf[n-1-j], buf[j]
	}
	return string(buf[:n])
}

// getMeshPeers returns peers that this node can communicate with based on ACL
func getMeshPeers(cfg *MeshHandlerConfig, node *Node) []*MeshPeerInfo {
	allNodes := cfg.Registry.ListOnline()
	peers := make([]*MeshPeerInfo, 0, len(allNodes))

	policy := cfg.PolicyEngine.GetPolicy()

	for _, n := range allNodes {
		if n.ID == node.ID {
			continue // Skip self
		}

		// Check ACL: can this node communicate with the other node?
		if !canCommunicate(node, n, policy) {
			continue
		}

		// Get peer's mesh IP
		peerIP := n.Metadata["mesh_ip"]
		if peerIP == "" {
			// Assign one if not exists
			peerIP = assignMeshIP(cfg, n, "")
		}

		peer := &MeshPeerInfo{
			NodeID:     n.ID,
			PublicKey:  n.PublicKey,
			Endpoints:  n.Endpoints,
			AllowedIPs: []string{peerIP + "/32"},
			DERPRegion: n.DERPRegion,
			DERPNodeID: n.Metadata["derp_node_id"],
			IsOnline:   n.Online,
			LastSeen:   n.LastSeen.Format("2006-01-02T15:04:05Z"),
			Tags:       n.Tags,
		}

		peers = append(peers, peer)
	}

	return peers
}

// canCommunicate checks if two nodes can communicate based on ACL policy
func canCommunicate(src, dst *Node, policy *policy.Policy) bool {
	// If no policy rules, allow all (default accept)
	if len(policy.Rules) == 0 {
		return true
	}

	// Check each rule
	for _, rule := range policy.Rules {
		if matchesRule(src, dst, rule) {
			return rule.Action == "accept"
		}
	}

	// Default deny if no rule matches
	return false
}

// matchesRule checks if a source-destination pair matches an ACL rule
func matchesRule(src, dst *Node, rule config.ACLRule) bool {
	// Check source
	srcMatch := matchesTagsOrCIDR(src, rule.Src)
	// Check destination
	dstMatch := matchesTagsOrCIDR(dst, rule.Dst)

	return srcMatch && dstMatch
}

// matchesTagsOrCIDR checks if a node matches a list of tags or CIDRs
func matchesTagsOrCIDR(node *Node, patterns []string) bool {
	for _, pattern := range patterns {
		// Check tag match
		for _, tag := range node.Tags {
			if tag == pattern {
				return true
			}
		}
		// Check CIDR match (if node has mesh IP)
		if ip, ok := node.Metadata["mesh_ip"]; ok {
			if cidrMatch(ip, pattern) {
				return true
			}
		}
		// Check "all" wildcard
		if pattern == "*" || pattern == "all" {
			return true
		}
	}
	return false
}

// cidrMatch checks if an IP matches a CIDR pattern
func cidrMatch(ip, cidr string) bool {
	// Simplified: exact match for now
	// In production, use net.IPNet.Contains
	return ip == cidr || cidr == "*"
}