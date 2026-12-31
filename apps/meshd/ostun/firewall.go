package ostun

import (
	"fmt"
	"strings"
)

// firewallScript is the PowerShell that adds (or replaces) an adapter's Windows
// firewall rules: inbound UDP to meshd itself (exe; direct WireGuard paths
// between peers) and ICMP echo on the mesh adapter (ping, for diagnosis) always;
// with app, also UDP to that program on the mesh adapter; with all, every
// inbound connection on the mesh adapter (meshd's packet filter has already
// applied the mesh ACL to what arrives there). Without all, Windows treats the
// adapter as an unidentified (public) network: apart from app, only services
// the firewall allows there are reachable from the mesh.
func firewallScript(ifname, exe, app string, all bool) (string, error) {
	if strings.ContainsAny(ifname, "'\"`$;") {
		return "", fmt.Errorf("interface name %q not allowed in a firewall rule", ifname)
	}
	for _, path := range []string{exe, app} {
		if strings.ContainsAny(path, "'\"`$;\r\n\u2018\u2019\u201a\u201b") { // PowerShell takes the curly ones as quotes too
			return "", fmt.Errorf("program path %q not allowed in a firewall rule", path)
		}
	}
	name := func(kind string) string { return "UzakEkran-Mesh-" + kind + "-" + ifname }
	kinds := []string{"In", "App", "UDP", "ICMP4", "ICMP6"}
	quoted := make([]string, len(kinds))
	for i, k := range kinds {
		quoted[i] = "'" + name(k) + "'"
	}
	lines := []string{
		"$ErrorActionPreference='Stop'",
		"foreach ($n in @(" + strings.Join(quoted, ",") + ")) { Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule }",
	}
	allow := func(kind, title, match string) {
		lines = append(lines, fmt.Sprintf("New-NetFirewallRule -Name '%s' -DisplayName 'Uzak Ekran Mesh %s (%s)' -Direction Inbound %s -Action Allow -Profile Any | Out-Null",
			name(kind), ifname, title, match))
	}
	allow("UDP", "WireGuard UDP", "-Program '"+exe+"' -Protocol UDP")
	allow("ICMP4", "ping", "-InterfaceAlias '"+ifname+"' -Protocol ICMPv4 -IcmpType 8")
	allow("ICMP6", "ping IPv6", "-InterfaceAlias '"+ifname+"' -Protocol ICMPv6 -IcmpType 128")
	if app != "" {
		allow("App", "ajan UDP", "-Program '"+app+"' -InterfaceAlias '"+ifname+"' -Protocol UDP")
	}
	if all {
		allow("In", "gelen", "-Description 'meshd: mesh ACL meshd paket filtresinde uygulanir' -InterfaceAlias '"+ifname+"'")
	}
	return strings.Join(lines, ";"), nil
}
