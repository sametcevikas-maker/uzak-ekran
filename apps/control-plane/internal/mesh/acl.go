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
//	"tag:NAME"                      nodes a panel user tagged NAME
//	                                (PUT /api/v1/nodes/:id/tags)
//	"node:ID"                       the node with exactly that ID
//	"100.64.0.0/16", "100.64.0.7"   nodes whose mesh address is inside;
//	                                as a source, the prefix itself
//
// Names and hostnames are not accepted: nodes choose them themselves, so
// a rule on them could be met by any newly enrolled node.
//
// With no rules at all nothing is allowed: nodes see no peers. Only
// approved nodes (see Store.Approve) are matched by any pattern.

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
	Company  string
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
		tag = strings.ToLower(tag)
		for _, t := range n.Tags {
			if strings.TrimPrefix(strings.ToLower(t), "tag:") == tag {
				return true
			}
		}
		return false
	}
	if id, ok := strings.CutPrefix(pattern, "node:"); ok {
		return n.ID == id
	}
	return false
}

// validPattern reports whether p is a pattern matchNode understands.
func validPattern(p string) bool {
	if isWildcard(p) {
		return true
	}
	if _, ok := parsePrefixPattern(p); ok {
		return true
	}
	if t, ok := strings.CutPrefix(p, "tag:"); ok {
		return t != ""
	}
	if id, ok := strings.CutPrefix(p, "node:"); ok {
		return id != ""
	}
	return false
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
		for _, p := range append(append([]string(nil), r.Src...), r.Dst...) {
			if !validPattern(p) {
				return fmt.Errorf("rule %d: %q is not *, tag:NAME, node:ID or an address/CIDR", i, p)
			}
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

type compiledRule struct {
	accept bool
	proto  string
	ports  []PortRange
	src    []string // prefixes for the packet filter
	srcAll bool
	dstAll bool
	srcIDs map[string]bool // nodes the source patterns select
	dstIDs map[string]bool
}

// policyView is the ACL evaluated against the current nodes. The store
// builds it once per map version, so a poll costs O(nodes), not
// O(nodes^2 * rules).
type policyView struct {
	rules   []compiledRule
	filters map[string][]FilterRule
	company map[string]string // by node ID
}

// compilePolicy evaluates rules against nodes. Invalid rules are skipped
// (ValidateRules refuses them when a policy is stored); no rules allow
// nothing.
func compilePolicy(rules []config.ACLRule, nodes []*aclNode) *policyView {
	v := &policyView{filters: make(map[string][]FilterRule, len(nodes)), company: make(map[string]string, len(nodes))}
	for _, n := range nodes {
		v.company[n.ID] = n.Company
	}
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
		cr := compiledRule{accept: action == "accept", proto: proto, ports: ports, srcIDs: map[string]bool{}, dstIDs: map[string]bool{}}
		seen := map[netip.Prefix]bool{}
		for _, p := range r.Src {
			if !validPattern(p) {
				continue
			}
			cr.srcAll = cr.srcAll || isWildcard(p)
			for _, pfx := range srcPrefixes(p, nodes) {
				if !seen[pfx] {
					seen[pfx] = true
					cr.src = append(cr.src, pfx.String())
				}
			}
			for _, n := range nodes {
				if matchNode(p, n) {
					cr.srcIDs[n.ID] = true
				}
			}
		}
		for _, p := range r.Dst {
			if !validPattern(p) {
				continue
			}
			cr.dstAll = cr.dstAll || isWildcard(p)
			for _, n := range nodes {
				if matchNode(p, n) {
					cr.dstIDs[n.ID] = true
				}
			}
		}
		if len(cr.src) == 0 {
			continue
		}
		v.rules = append(v.rules, cr)
		fr := FilterRule{Action: action, Src: cr.src, Proto: proto, Ports: ports}
		for id := range cr.dstIDs {
			v.filters[id] = append(v.filters[id], fr)
		}
	}
	for _, n := range nodes {
		if v.filters[n.ID] == nil {
			v.filters[n.ID] = []FilterRule{}
		}
	}
	return v
}

// related reports whether a and b are peers: they belong to the same company
// and some accept rule lets one reach the other. Deny rules and ports are left
// to the receiving node's packet filter; it need not know about companies,
// since only peers can send it anything.
func (v *policyView) related(a, b string) bool {
	if v.company[a] != v.company[b] {
		return false
	}
	for _, r := range v.rules {
		if !r.accept {
			continue
		}
		if (r.srcIDs[a] && r.dstIDs[b]) || (r.srcIDs[b] && r.dstIDs[a]) {
			return true
		}
	}
	return false
}

// compileFilter returns dst's packet filter.
func compileFilter(rules []config.ACLRule, nodes []*aclNode, dst *aclNode) []FilterRule {
	found := false
	for _, n := range nodes {
		found = found || n == dst
	}
	if !found {
		nodes = append(append([]*aclNode(nil), nodes...), dst)
	}
	return compilePolicy(rules, nodes).filters[dst.ID]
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
