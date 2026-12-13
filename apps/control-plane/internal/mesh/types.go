// Package mesh is the control plane side of the mesh VPN: it gives each
// node a stable mesh address, keeps the nodes' WireGuard and disco keys,
// their endpoints and home DERP region, and hands every node a network map
// (its peers, the DERP map and its packet filter). meshd fetches the map
// with a long poll.
//
// The wire types below are the contract with apps/meshd/control; keep the
// two in step.
package mesh

import "time"

// LoginRequest is POST /api/v1/mesh/login. The caller is identified by its
// node token; the body carries its mesh keys.
type LoginRequest struct {
	// NodeKey is the WireGuard public key (base64, 32 bytes).
	NodeKey string `json:"node_key"`
	// DiscoKey is the path discovery public key (base64, 32 bytes).
	DiscoKey string `json:"disco_key"`
	Hostname string `json:"hostname"`
	OS       string `json:"os"`
	Version  string `json:"version"`
	// RequestedAddresses are addresses the node had before (for example
	// across a control plane restart). They are kept when still free.
	RequestedAddresses []string `json:"requested_addresses,omitempty"`
	Endpoints          []string `json:"endpoints,omitempty"`
	HomeDERP           int      `json:"home_derp,omitempty"`
}

// PollRequest is POST /api/v1/mesh/poll. It reports the node's current
// endpoints and waits until the network map is newer than Version.
type PollRequest struct {
	Version   uint64   `json:"version"`
	NodeKey   string   `json:"node_key"`
	Endpoints []string `json:"endpoints,omitempty"`
	HomeDERP  int      `json:"home_derp,omitempty"`
}

// NetMap is a node's view of the mesh.
type NetMap struct {
	Version uint64 `json:"version"`
	// Unchanged is set when a poll timed out without a newer map; the
	// other fields are then empty.
	Unchanged    bool         `json:"unchanged,omitempty"`
	Self         *SelfNode    `json:"self,omitempty"`
	Peers        []PeerNode   `json:"peers"`
	DERPMap      *DERPMap     `json:"derp_map,omitempty"`
	PacketFilter []FilterRule `json:"packet_filter"`
}

// SelfNode is the polling node itself.
type SelfNode struct {
	NodeID    string    `json:"node_id"`
	Name      string    `json:"name"`
	Addresses []string  `json:"addresses"`
	NodeKey   string    `json:"node_key"`
	KeyExpiry time.Time `json:"key_expiry"`
	// PendingApproval: a panel user has not let the node into the mesh
	// yet. The map then has no peers; meshd keeps polling and starts its
	// engine once a map without this flag arrives.
	PendingApproval bool `json:"pending_approval,omitempty"`
}

// PeerNode is a peer the node may talk to.
type PeerNode struct {
	NodeID     string    `json:"node_id"`
	Name       string    `json:"name"`
	NodeKey    string    `json:"node_key"`
	DiscoKey   string    `json:"disco_key"`
	Addresses  []string  `json:"addresses"`
	AllowedIPs []string  `json:"allowed_ips"`
	Endpoints  []string  `json:"endpoints"`
	HomeDERP   int       `json:"home_derp"`
	Online     bool      `json:"online"`
	LastSeen   time.Time `json:"last_seen"`
	KeyExpiry  time.Time `json:"key_expiry"`
}

// DERPMap lists the relay servers.
type DERPMap struct {
	// HomeRegion is the region a node uses when it has no preference.
	HomeRegion  int          `json:"home_region"`
	Regions     []DERPRegion `json:"regions"`
	STUNServers []string     `json:"stun_servers,omitempty"`
}

// DERPRegion is a group of relay servers.
type DERPRegion struct {
	RegionID   int        `json:"region_id"`
	RegionCode string     `json:"region_code"`
	RegionName string     `json:"region_name"`
	Nodes      []DERPNode `json:"nodes"`
}

// DERPNode is one relay server.
type DERPNode struct {
	Name string `json:"name"`
	// URL is the relay's WebSocket URL, for example wss://derp.example.com/derp.
	URL string `json:"url"`
	// STUN is the relay's STUN address (host:port); empty if none.
	STUN string `json:"stun,omitempty"`
	// PublicKey pins the relay's key (base64); empty: not pinned.
	PublicKey string `json:"public_key,omitempty"`
	// Insecure skips TLS verification (self-signed development relays).
	Insecure bool `json:"insecure,omitempty"`
}

// FilterRule decides on packets that start a new flow towards the node.
// Rules are checked in order and the first match wins; a packet no rule
// matches is dropped. Replies to flows the node started are always let in.
type FilterRule struct {
	Action string `json:"action"` // accept or deny
	// Src are the source prefixes the rule applies to.
	Src []string `json:"src"`
	// Proto is tcp, udp or icmp; empty matches every protocol.
	Proto string `json:"proto,omitempty"`
	// Ports are destination port ranges; empty matches every port.
	Ports []PortRange `json:"ports,omitempty"`
}

// PortRange is an inclusive range of ports.
type PortRange struct {
	First uint16 `json:"first"`
	Last  uint16 `json:"last"`
}

// VerifyRequest is POST /api/v1/mesh/derp/verify, sent by DERP servers.
type VerifyRequest struct {
	NodeKey string `json:"node_key"`
}

// VerifyResponse answers a VerifyRequest.
type VerifyResponse struct {
	Allowed bool   `json:"allowed"`
	NodeID  string `json:"node_id,omitempty"`
}
