package mesh

import (
	"net/netip"
	"slices"
	"testing"

	"uzek.local/control-plane/internal/config"
)

func aclN(id string, v4 string, tags ...string) *aclNode {
	a := netip.MustParseAddr(v4)
	return &aclNode{ID: id, Name: id, Tags: tags, Addrs: []netip.Addr{a}}
}

func TestNoRulesAllowNothing(t *testing.T) {
	a, b := aclN("a", "100.64.0.1"), aclN("b", "100.64.0.2")
	nodes := []*aclNode{a, b}
	if f := compileFilter(nil, nodes, a); f == nil || len(f) != 0 {
		t.Fatalf("filter with no rules: %+v", f)
	}
	if v := compilePolicy([]config.ACLRule{}, nodes); v.related("a", "b") {
		t.Fatal("nodes are peers without any rule")
	}
}

func TestAllowAllRule(t *testing.T) {
	n := aclN("a", "100.64.0.1")
	f := compileFilter([]config.ACLRule{{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}}}, []*aclNode{n}, n)
	if len(f) != 1 || f[0].Action != "accept" || !slices.Equal(f[0].Src, []string{"0.0.0.0/0", "::/0"}) {
		t.Fatalf("got %+v", f)
	}
}

func TestCompileFilterTags(t *testing.T) {
	admin := aclN("admin", "100.64.0.1", "admin")
	server := aclN("server", "100.64.0.2", "server")
	other := aclN("other", "100.64.0.3")
	nodes := []*aclNode{admin, server, other}
	rules := []config.ACLRule{
		{Action: "accept", Src: []string{"tag:admin"}, Dst: []string{"tag:server"}, Ports: []string{"22", "8000-8100"}, Protocol: "tcp"},
		{Action: "accept", Src: []string{"node:server"}, Dst: []string{"100.64.0.1"}, Protocol: "icmp"},
	}
	f := compileFilter(rules, nodes, server)
	if len(f) != 1 || !slices.Equal(f[0].Src, []string{"100.64.0.1/32"}) || f[0].Proto != "tcp" ||
		!slices.Equal(f[0].Ports, []PortRange{{22, 22}, {8000, 8100}}) {
		t.Fatalf("server filter: %+v", f)
	}
	if f := compileFilter(rules, nodes, other); len(f) != 0 {
		t.Fatalf("other filter: %+v", f)
	}
	fa := compileFilter(rules, nodes, admin)
	if len(fa) != 1 || fa[0].Src[0] != "100.64.0.2/32" || fa[0].Proto != "icmp" {
		t.Fatalf("admin filter: %+v", fa)
	}
	if !acceptsFrom(f, admin.Addrs) || acceptsFrom(f, other.Addrs) {
		t.Fatal("acceptsFrom")
	}
}

func TestValidateRules(t *testing.T) {
	bad := [][]config.ACLRule{
		{{Action: "allow", Src: []string{"*"}, Dst: []string{"*"}}},
		{{Action: "accept", Dst: []string{"*"}}},
		{{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}, Ports: []string{"70000"}}},
		{{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}, Ports: []string{"90-80"}}},
		{{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}, Protocol: "sctp"}},
		// Names are chosen by the nodes themselves.
		{{Action: "accept", Src: []string{"ops-laptop"}, Dst: []string{"*"}}},
		{{Action: "accept", Src: []string{"*"}, Dst: []string{"tag:"}}},
	}
	for i, r := range bad {
		if ValidateRules(r) == nil {
			t.Errorf("rule set %d accepted", i)
		}
	}
	good := []config.ACLRule{{Action: "deny", Src: []string{"tag:x"}, Dst: []string{"*"}, Ports: []string{"*"}, Protocol: "*"}}
	if err := ValidateRules(good); err != nil {
		t.Fatal(err)
	}
}

func TestNamesDoNotMatch(t *testing.T) {
	n := &aclNode{ID: "ops-laptop", Name: "ops-laptop", Hostname: "ops-laptop", Addrs: []netip.Addr{netip.MustParseAddr("100.64.0.9")}}
	if matchNode("ops-laptop", n) || matchNode("OPS-LAPTOP", n) || matchNode("node:OPS-LAPTOP", n) || !matchNode("node:ops-laptop", n) {
		t.Fatal("name matching")
	}
	n.Tags = []string{"server"}
	if !matchNode("tag:Server", n) || matchNode("tag:serv", n) {
		t.Fatal("tag matching")
	}
}
