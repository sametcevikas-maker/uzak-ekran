package desktop

import (
	"context"
	"errors"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"time"
)

// Where a computer's Windows Remote Desktop is reached.
//
// The agent reports the addresses of its network adapters and its RDP port
// while it runs. They are kept with the node, because the private mode has to
// reach a computer that sits at its sign-in screen, where no agent runs yet.
// An address set in the panel takes the place of the reported ones.

// Node metadata keys.
const (
	metaManual    = "rdp_address"   // host or host:port, set in the panel
	metaAddresses = "rdp_addresses" // comma separated IPs, reported by the agent
	metaPort      = "rdp_port"      // reported by the agent
	metaState     = "rdp_state"     // "on", "off" or "unsupported", reported by the agent
)

// What the agent says about Remote Desktop on its computer.
const (
	StateOn          = "on"
	StateOff         = "off"         // turned off in Windows' settings
	StateUnsupported = "unsupported" // Windows Home cannot be connected to
)

const (
	defaultRDPPort = 3389
	maxAddresses   = 16
)

var errBadAddress = errors.New("address must be a host name or IP address, optionally with :port")

// parseAddress checks an address typed in the panel and returns it as
// host:port.
func parseAddress(s string) (string, error) {
	s = strings.TrimSpace(s)
	host, port := s, strconv.Itoa(defaultRDPPort)
	if h, p, err := net.SplitHostPort(s); err == nil {
		host, port = h, p
	} else if strings.HasPrefix(s, "[") && strings.HasSuffix(s, "]") {
		host = s[1 : len(s)-1]
	}
	if n, err := strconv.Atoi(port); err != nil || n < 1 || n > 65535 {
		return "", errBadAddress
	}
	if _, err := netip.ParseAddr(host); err != nil && !validHostname(host) {
		return "", errBadAddress
	}
	return net.JoinHostPort(host, port), nil
}

func validHostname(h string) bool {
	if h == "" || len(h) > 253 {
		return false
	}
	for _, label := range strings.Split(strings.TrimSuffix(h, "."), ".") {
		if label == "" || len(label) > 63 || label[0] == '-' || label[len(label)-1] == '-' {
			return false
		}
		for _, c := range label {
			if (c < 'a' || c > 'z') && (c < 'A' || c > 'Z') && (c < '0' || c > '9') && c != '-' && c != '_' {
				return false
			}
		}
	}
	return true
}

// Report is the agent's "desktop-info" message.
type Report struct {
	State     string   `json:"state"`
	Port      int      `json:"port"`
	Addresses []string `json:"addresses"`
}

// metadata returns the report as node metadata, without anything that is not
// a usable address. The control plane connects to these addresses, so
// loopback (the server itself) and multicast are left out.
func (r Report) metadata() map[string]string {
	var addrs []string
	for _, a := range r.Addresses {
		ip, err := netip.ParseAddr(strings.TrimSpace(a))
		if err != nil || ip.Zone() != "" {
			continue
		}
		ip = ip.Unmap()
		if ip.IsLoopback() || ip.IsUnspecified() || ip.IsMulticast() || ip.IsLinkLocalUnicast() {
			continue
		}
		if s := ip.String(); !slices.Contains(addrs, s) && len(addrs) < maxAddresses {
			addrs = append(addrs, s)
		}
	}
	port := r.Port
	if port < 1 || port > 65535 {
		port = defaultRDPPort
	}
	state := r.State
	switch state {
	case StateOn, StateOff, StateUnsupported:
	default:
		state = ""
	}
	return map[string]string{
		metaAddresses: strings.Join(addrs, ","),
		metaPort:      strconv.Itoa(port),
		metaState:     state,
	}
}

// candidates returns the addresses to try, best first.
func candidates(meta map[string]string) []string {
	if manual := meta[metaManual]; manual != "" {
		return []string{manual}
	}
	port := meta[metaPort]
	if port == "" {
		port = strconv.Itoa(defaultRDPPort)
	}
	var out []string
	for _, a := range strings.Split(meta[metaAddresses], ",") {
		if a != "" {
			out = append(out, net.JoinHostPort(a, port))
		}
	}
	return out
}

// dialFunc is net.Dialer.DialContext; tests replace it.
type dialFunc func(ctx context.Context, network, address string) (net.Conn, error)

// headStart is how long an address is tried alone before the next one joins.
const headStart = 250 * time.Millisecond

// firstReachable returns the first address that accepts a TCP connection, or
// "" when none does before ctx ends. Addresses early in the list get a head
// start.
func firstReachable(ctx context.Context, dial dialFunc, addrs []string) string {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	results := make(chan string, len(addrs))
	for i, addr := range addrs {
		go func() {
			select {
			case <-time.After(time.Duration(i) * headStart):
			case <-ctx.Done():
				results <- ""
				return
			}
			conn, err := dial(ctx, "tcp", addr)
			if err != nil {
				results <- ""
				return
			}
			conn.Close()
			results <- addr
		}()
	}
	for range addrs {
		if addr := <-results; addr != "" {
			return addr
		}
	}
	return ""
}
