package mesh

import (
	"fmt"
	"net/netip"
	"strconv"
	"strings"

	"uzek.local/control-plane/internal/config"
)

// ACL patterns (policy.default_acl src/dst):
//
//	"*", "all", "autogroup:member"  every node
//	"tag:NAME"                      nodes tagged NAME (or "tag:NAME")
//	"node:ID"                       the node with that ID
//	"100.64.0.0/16", "100.64.0.7"   nodes whose mesh address is inside;
//	                                as a source, the prefix itself
//	anything else                   a node ID, name or hostname
//
// With no rules at all every node may reach every other node.

var (
	allV4 = netip.MustParsePrefix("0.0.0.0/0")
	allV6 = netip.MustParsePrefix("::/0")
)

// aclNode is what the ACL sees of a node.
type aclNode struct {
	ID       string
	Name     string
	Hostname string
	Tags     []string
	Addrs    []netip.Addr
}

func isWildcard(p string) bool {
	switch strings.ToLower(p) {
	case "*", "all", "autogroup:member":
		return true
	}
	return false
}

func parsePrefixPattern(p string) (netip.Prefix, bool) {
	if pfx, err := netip.ParsePrefix(p); err == nil {
		return pfx.Masked(), true
	}
	if a, err := netip.ParseAddr(p); err == nil {
		return netip.PrefixFrom(a, a.BitLen()), true
	}
	return netip.Prefix{}, false
}

// matchNode reports whether pattern selects n.
func matchNode(pattern string, n *aclNode) bool {
	if isWildcard(pattern) {
		return true
	}
	if pfx, ok := parsePrefixPattern(pattern); ok {
		for _, a := range n.Addrs {
			if pfx.Contains(a) {
				return true
			}
		}
		return false
	}
	if tag, ok := strings.CutPrefix(pattern, "tag:"); ok {
		for _, t := range n.Tags {
			if t == tag || t == pattern {
				return true
			}
		}
		return false
	}
	if id, ok := strings.CutPrefix(pattern, "node:"); ok {
		return n.ID == id
	}
	return n.ID == pattern || strings.EqualFold(n.Name, pattern) || strings.EqualFold(n.Hostname, pattern)
}

// srcPrefixes turns a source pattern into prefixes.
func srcPrefixes(pattern string, nodes []*aclNode) []netip.Prefix {
	if isWildcard(pattern) {
		return []netip.Prefix{allV4, allV6}
	}
	if pfx, ok := parsePrefixPattern(pattern); ok {
		return []netip.Prefix{pfx}
	}
	var out []netip.Prefix
	for _, n := range nodes {
		if matchNode(pattern, n) {
			for _, a := range n.Addrs {
				out = append(out, netip.PrefixFrom(a, a.BitLen()))
			}
		}
	}
	return out
}

// parseProto normalizes an ACL protocol.
func parseProto(s string) (string, error) {
	switch p := strings.ToLower(strings.TrimSpace(s)); p {
	case "", "*", "any", "all":
		return "", nil
	case "tcp", "udp", "icmp":
		return p, nil
	default:
		return "", fmt.Errorf("unknown protocol %q (use tcp, udp, icmp or *)", s)
	}
}

// parsePorts turns "*", "22", "8000-8100" into ranges; nil means all ports.
func parsePorts(ss []string) ([]PortRange, error) {
	var out []PortRange
	for _, s := range ss {
		s = strings.TrimSpace(s)
		if s == "" || s == "*" {
			return nil, nil
		}
		lo, hi, isRange := strings.Cut(s, "-")
		first, err := strconv.ParseUint(lo, 10, 16)
		if err != nil {
			return nil, fmt.Errorf("bad port %q", s)
		}
		last := first
		if isRange {
			if last, err = strconv.ParseUint(hi, 10, 16); err != nil || last < first {
				return nil, fmt.Errorf("bad port range %q", s)
			}
		}
		out = append(out, PortRange{First: uint16(first), Last: uint16(last)})
	}
	return out, nil
}

// ValidateRules checks an ACL before it is stored.
func ValidateRules(rules []config.ACLRule) error {
	for i, r := range rules {
		switch strings.ToLower(r.Action) {
		case "accept", "deny":
		default:
			return fmt.Errorf("rule %d: action must be accept or deny", i)
		}
		if len(r.Src) == 0 || len(r.Dst) == 0 {
			return fmt.Errorf("rule %d: src and dst are required", i)
		}
		if _, err := parseProto(r.Protocol); err != nil {
			return fmt.Errorf("rule %d: %w", i, err)
		}
		if _, err := parsePorts(r.Ports); err != nil {
			return fmt.Errorf("rule %d: %w", i, err)
		}
	}
	return nil
}

// compileFilter returns the packet filter for dst: the rules whose dst
// selects it, with sources turned into prefixes. Invalid rules are skipped
// (ValidateRules refuses them when a policy is stored).
func compileFilter(rules []config.ACLRule, nodes []*aclNode, dst *aclNode) []FilterRule {
	if len(rules) == 0 {
		return []FilterRule{{Action: "accept", Src: []string{allV4.String(), allV6.String()}}}
	}
	out := []FilterRule{}
	for _, r := range rules {
		action := strings.ToLower(r.Action)
		if action != "accept" && action != "deny" {
			continue
		}
		proto, err := parseProto(r.Protocol)
		if err != nil {
			continue
		}
		ports, err := parsePorts(r.Ports)
		if err != nil {
			continue
		}
		selected := false
		for _, p := range r.Dst {
			if matchNode(p, dst) {
				selected = true
				break
			}
		}
		if !selected {
			continue
		}
		seen := map[netip.Prefix]bool{}
		var src []string
		for _, p := range r.Src {
			for _, pfx := range srcPrefixes(p, nodes) {
				if !seen[pfx] {
					seen[pfx] = true
					src = append(src, pfx.String())
				}
			}
		}
		if len(src) == 0 {
			continue
		}
		out = append(out, FilterRule{Action: action, Src: src, Proto: proto, Ports: ports})
	}
	return out
}

// acceptsFrom reports whether some accept rule in filter covers one of addrs.
// It ignores deny rules and ports: it decides whether two nodes are peers at
// all, and the filter on the receiving node decides per packet.
func acceptsFrom(filter []FilterRule, addrs []netip.Addr) bool {
	for _, r := range filter {
		if r.Action != "accept" {
			continue
		}
		for _, s := range r.Src {
			pfx, err := netip.ParsePrefix(s)
			if err != nil {
				continue
			}
			for _, a := range addrs {
				if pfx.Contains(a) {
					return true
				}
			}
		}
	}
	return false
}
