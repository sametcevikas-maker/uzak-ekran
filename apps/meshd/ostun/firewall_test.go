package ostun

import (
	"strings"
	"testing"
)

const (
	testMeshd = `C:\Program Files\UzakEkran\mesh\meshd.exe`
	testAgent = `C:\Program Files\UzakEkran\UzakEkran.Agent.exe`
)

// rule returns the part of the script that adds one rule.
func rule(t *testing.T, script, name string) string {
	t.Helper()
	for _, line := range strings.Split(script, ";") {
		if strings.HasPrefix(line, "New-NetFirewallRule -Name '"+name+"' ") {
			return line
		}
	}
	return ""
}

func TestFirewallLetsTheAgentInOnlyOnTheMeshAdapter(t *testing.T) {
	script, err := firewallScript("UzakMesh", testMeshd, testAgent, false)
	if err != nil {
		t.Fatal(err)
	}
	app := rule(t, script, "UzakEkran-Mesh-App-UzakMesh")
	for _, want := range []string{"-Direction Inbound", "-Program '" + testAgent + "'", "-InterfaceAlias 'UzakMesh'", "-Protocol UDP", "-Action Allow", "-Profile Any"} {
		if !strings.Contains(app, want) {
			t.Errorf("%s missing in %q", want, app)
		}
	}
	if r := rule(t, script, "UzakEkran-Mesh-In-UzakMesh"); r != "" {
		t.Errorf("everything is let in: %s", r)
	}
}

func TestFirewallRulesOfAnEarlierRunGo(t *testing.T) {
	script, err := firewallScript("UzakMesh", testMeshd, "", false)
	if err != nil {
		t.Fatal(err)
	}
	if r := rule(t, script, "UzakEkran-Mesh-App-UzakMesh"); r != "" {
		t.Errorf("a rule without a program: %s", r)
	}
	remove := strings.Split(script, ";")[1]
	for _, kind := range []string{"In", "App", "UDP", "ICMP4", "ICMP6"} {
		if !strings.Contains(remove, "'UzakEkran-Mesh-"+kind+"-UzakMesh'") {
			t.Errorf("the %s rule stays: %s", kind, remove)
		}
	}
}

func TestFirewallRefusesPathsThatEndTheQuote(t *testing.T) {
	for _, bad := range []string{`C:\a'; calc; '\x.exe`, "C:\\a\u2019\\x.exe", `C:\$x\x.exe`} {
		if _, err := firewallScript("UzakMesh", testMeshd, bad, false); err == nil {
			t.Errorf("%q accepted", bad)
		}
	}
	if _, err := firewallScript("a'b", testMeshd, "", false); err == nil {
		t.Error("interface name with a quote accepted")
	}
}
