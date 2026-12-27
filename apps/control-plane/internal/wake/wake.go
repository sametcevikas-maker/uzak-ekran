// Package wake lets a panel user wake a sleeping computer (Wake-on-LAN).
//
// The packet that wakes a computer only travels on its own local network,
// where the control plane usually is not (it runs in a container). So every
// agent reports the networks it is on, and an agent that is awake on the same
// network as the sleeping computer sends the packet.
package wake

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"net"
	"net/http"
	"net/netip"
	"sync"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"
)

// metaNetworks is the node metadata key with the networks an agent reported,
// as JSON. The panel reads it too (lib/wake.ts).
const metaNetworks = "wake_networks"

const (
	maxNetworks = 8
	maxSenders  = 3
	maxMessage  = 200
)

// Nodes keeps what the agents report about themselves (the node registry).
type Nodes interface {
	Metadata(nodeID string) (map[string]string, bool)
	UpdateMetadata(nodeID string, changes map[string]string) error
}

// Options configures a Service.
type Options struct {
	// SendToAgent delivers a message to a node's agent; false when it is not
	// connected.
	SendToAgent func(nodeID string, message []byte) bool
	// AnswerTimeout is how long to wait for the agents to say they sent it.
	AnswerTimeout time.Duration
	// SameCompany says whether two computers may help each other; nil: always.
	SameCompany func(nodeID, other string) bool
	// Visible says whether whoever asks may know of a computer; nil: always.
	Visible func(c *gin.Context, nodeID string) bool
	Log     *zap.SugaredLogger
}

// network is a local network a computer is on.
type network struct {
	MAC    string `json:"mac"`    // the computer's own address there
	Subnet string `json:"subnet"` // 192.168.1.0/24
	// Gateway is the router's hardware address, "" when unknown. Homes share
	// subnets, but not routers.
	Gateway string `json:"gateway,omitempty"`
	Wired   bool   `json:"wired"`
	// Wake is whether the network adapter is set to wake the computer; nil
	// when Windows does not say.
	Wake *bool `json:"wake,omitempty"`
}

func (n network) sameAs(o network) bool {
	return n.Subnet == o.Subnet && (n.Gateway == o.Gateway || n.Gateway == "" || o.Gateway == "")
}

type answer struct {
	from string
	err  string // "" when the packet was sent
}

// Service keeps the computers' networks and passes wake requests to agents.
type Service struct {
	opts  Options
	nodes Nodes

	mu sync.Mutex
	// senders are the connected agents that can send the packet: older ones do
	// not know the message and would never answer.
	senders map[string]bool
	waiting map[string]chan answer // by request id
}

// New returns a Service.
func New(nodes Nodes, opts Options) *Service {
	if opts.AnswerTimeout == 0 {
		opts.AnswerTimeout = 8 * time.Second
	}
	if opts.SameCompany == nil {
		opts.SameCompany = func(string, string) bool { return true }
	}
	if opts.Log == nil {
		opts.Log = zap.NewNop().Sugar()
	}
	return &Service{opts: opts, nodes: nodes, senders: map[string]bool{}, waiting: map[string]chan answer{}}
}

// RegisterRoutes mounts the API on use, a group that lets in panel users who may
// use the computer :id.
//
//	POST /nodes/:id/wake   {via}: the computer that sent the packet, "" for one the caller may not see
func (s *Service) RegisterRoutes(use gin.IRoutes) {
	use.POST("/nodes/:id/wake", s.wake)
}

func fail(c *gin.Context, status int, code, msg string) {
	c.AbortWithStatusJSON(status, gin.H{"code": code, "error": msg})
}

func (s *Service) wake(c *gin.Context) {
	nodeID := c.Param("id")
	meta, ok := s.nodes.Metadata(nodeID)
	if !ok {
		fail(c, http.StatusNotFound, "node_not_found", "node not found")
		return
	}
	target := parseNetworks([]byte(meta[metaNetworks]))
	if len(target) == 0 {
		fail(c, http.StatusConflict, "no_address", "this computer's agent never reported its network address")
		return
	}

	answers := make(chan answer, maxSenders)
	id := requestID()
	s.mu.Lock()
	s.waiting[id] = answers
	candidates := make([]string, 0, len(s.senders))
	for sender := range s.senders {
		if sender != nodeID && s.opts.SameCompany(nodeID, sender) {
			candidates = append(candidates, sender)
		}
	}
	s.mu.Unlock()
	defer func() {
		s.mu.Lock()
		delete(s.waiting, id)
		s.mu.Unlock()
	}()

	asked := 0
	for _, sender := range candidates {
		macs := s.sharedAddresses(target, sender)
		if len(macs) == 0 {
			continue
		}
		msg, _ := json.Marshal(gin.H{"type": "wake", "payload": gin.H{"id": id, "macs": macs}})
		if s.opts.SendToAgent != nil && s.opts.SendToAgent(sender, msg) {
			asked++
		}
		if asked == maxSenders {
			break
		}
	}
	if asked == 0 {
		fail(c, http.StatusConflict, "no_sender", "no other computer is awake on this computer's network")
		return
	}

	ctx, cancel := context.WithTimeout(c.Request.Context(), s.opts.AnswerTimeout)
	defer cancel()
	for {
		select {
		case a := <-answers:
			if a.err == "" {
				s.opts.Log.Infow("Wake-on-LAN packet sent", "nodeID", nodeID, "via", a.from)
				if s.opts.Visible != nil && !s.opts.Visible(c, a.from) {
					a.from = ""
				}
				c.JSON(http.StatusOK, gin.H{"via": a.from})
				return
			}
			s.opts.Log.Warnw("Wake-on-LAN packet not sent", "nodeID", nodeID, "via", a.from, "error", a.err)
			if asked--; asked == 0 {
				fail(c, http.StatusBadGateway, "not_sent", a.err)
				return
			}
		case <-ctx.Done():
			fail(c, http.StatusGatewayTimeout, "no_answer", "the computer asked to send the packet did not answer")
			return
		}
	}
}

// sharedAddresses returns the target's hardware addresses on the networks the
// sender is on too.
func (s *Service) sharedAddresses(target []network, sender string) []string {
	meta, _ := s.nodes.Metadata(sender)
	own := parseNetworks([]byte(meta[metaNetworks]))
	var macs []string
	for _, t := range target {
		for _, o := range own {
			if t.sameAs(o) {
				macs = append(macs, t.MAC)
				break
			}
		}
	}
	return macs
}

// HandleAgentMessage takes the messages about waking from an agent's signaling
// connection. It returns false for every other message, except "join", which
// it only looks at.
func (s *Service) HandleAgentMessage(nodeID, msgType string, raw []byte) bool {
	switch msgType {
	case "join":
		// A new connection, perhaps of an older agent. The addresses stay: the
		// computer can still be woken by them.
		s.mu.Lock()
		delete(s.senders, nodeID)
		s.mu.Unlock()
		return false
	case "network-info":
		var m struct {
			Networks json.RawMessage `json:"networks"`
		}
		if err := json.Unmarshal(raw, &m); err != nil {
			s.opts.Log.Warnw("Bad network-info message", "nodeID", nodeID, "error", err)
			return true
		}
		s.mu.Lock()
		s.senders[nodeID] = true
		s.mu.Unlock()
		// A computer between two networks reports none. The last ones it had are
		// still the best way to find it.
		if networks := parseNetworks(m.Networks); len(networks) > 0 {
			value, _ := json.Marshal(networks)
			if err := s.nodes.UpdateMetadata(nodeID, map[string]string{metaNetworks: string(value)}); err != nil {
				s.opts.Log.Warnw("Could not save the computer's networks", "nodeID", nodeID, "error", err)
			}
		}
		return true
	case "wake-result":
		var m struct {
			ID    string `json:"id"`
			Error string `json:"error"`
		}
		if err := json.Unmarshal(raw, &m); err != nil {
			s.opts.Log.Warnw("Bad wake-result message", "nodeID", nodeID, "error", err)
			return true
		}
		s.mu.Lock()
		answers := s.waiting[m.ID]
		s.mu.Unlock()
		select {
		case answers <- answer{from: nodeID, err: clip(m.Error)}:
		default: // too late, or one answer too many
		}
		return true
	}
	return false
}

// parseNetworks reads networks as an agent sends them, leaving out what is not
// a usable one.
func parseNetworks(raw []byte) []network {
	var all []network
	if json.Unmarshal(raw, &all) != nil {
		return nil
	}
	networks := make([]network, 0, min(len(all), maxNetworks))
	for _, n := range all {
		mac, macOK := hardwareAddress(n.MAC)
		subnet, err := netip.ParsePrefix(n.Subnet)
		if !macOK || err != nil || !subnet.Addr().Is4() || len(networks) == maxNetworks {
			continue
		}
		n.MAC, n.Subnet = mac, subnet.Masked().String()
		n.Gateway, _ = hardwareAddress(n.Gateway)
		networks = append(networks, n)
	}
	return networks
}

// hardwareAddress brings an Ethernet address into one form, aa:bb:cc:dd:ee:ff.
func hardwareAddress(s string) (string, bool) {
	mac, err := net.ParseMAC(s)
	if err != nil || len(mac) != 6 {
		return "", false
	}
	return mac.String(), true
}

func requestID() string {
	var b [16]byte
	_, _ = rand.Read(b[:])
	return hex.EncodeToString(b[:])
}

func clip(s string) string {
	if r := []rune(s); len(r) > maxMessage {
		return string(r[:maxMessage])
	}
	return s
}
