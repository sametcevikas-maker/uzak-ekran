package ostun

import (
	"crypto/sha256"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"

	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/tun"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// The Windows router uses the IP Helper API (winipcfg), like WireGuard for
// Windows. wintun.dll must sit next to meshd.exe.
type windowsRouter struct {
	luid winipcfg.LUID
	logf func(string, ...any)

	mu     sync.Mutex
	addrs  []netip.Prefix
	routes []netip.Prefix
	first  bool
	noV6   bool // IPv6 is off on the adapter
}

func open(opts Options) (tun.Device, Router, error) {
	tun.WintunTunnelType = "UzakEkran"
	// A fixed GUID per name keeps the adapter (and Windows' network profile
	// for it) the same across restarts instead of adding "Network 2, 3...".
	guid := adapterGUID(opts.Name)
	dev, err := tun.CreateTUNWithRequestedGUID(opts.Name, &guid, opts.MTU)
	if err != nil {
		return nil, nil, fmt.Errorf("ostun: creating Wintun adapter %s (is wintun.dll next to meshd.exe?): %w", opts.Name, err)
	}
	nt, ok := dev.(*tun.NativeTun)
	if !ok {
		dev.Close()
		return nil, nil, errors.New("ostun: unexpected TUN type")
	}
	r := &windowsRouter{luid: winipcfg.LUID(nt.LUID()), logf: opts.Logf, first: true}
	for _, fam := range []winipcfg.AddressFamily{windows.AF_INET, windows.AF_INET6} {
		if err := r.setInterface(fam, opts.MTU); err != nil {
			if fam == windows.AF_INET {
				dev.Close()
				return nil, nil, err
			}
			r.noV6 = true
			r.logf("ostun: IPv6 on %s: %v (IPv6 disabled?); mesh IPv6 addresses are not used", opts.Name, err)
		}
	}
	if err := firewallRules(opts.Name, opts.Firewall); err != nil {
		r.logf("ostun: firewall rules: %v (direct paths and inbound mesh traffic may be blocked)", err)
	}
	return dev, r, nil
}

func (r *windowsRouter) setInterface(fam winipcfg.AddressFamily, mtu int) error {
	ipif, err := r.luid.IPInterface(fam)
	if err != nil {
		return err
	}
	ipif.RouterDiscoveryBehavior = winipcfg.RouterDiscoveryDisabled
	ipif.DadTransmits = 0
	ipif.ManagedAddressConfigurationSupported = false
	ipif.OtherStatefulConfigurationSupported = false
	if mtu > 0 {
		ipif.NLMTU = uint32(mtu)
	}
	return ipif.Set()
}

func (r *windowsRouter) Set(addrs, routes []netip.Prefix) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	addrs, routes = hostPrefixes(addrs), normalize(routes)
	if r.noV6 {
		addrs, routes = only4(addrs), only4(routes)
	}

	if r.first {
		// Start clean: a previous meshd may have left addresses or routes
		// on the same adapter.
		_ = r.luid.FlushRoutes(windows.AF_UNSPEC)
		_ = r.luid.FlushIPAddresses(windows.AF_UNSPEC)
		r.first = false
	}

	add, del := diff(r.addrs, addrs)
	for _, p := range del {
		if err := r.luid.DeleteIPAddress(p); err != nil {
			r.logf("ostun: removing %s: %v", p, err)
		}
	}
	for _, p := range add {
		if err := r.luid.AddIPAddress(p); err != nil && !errors.Is(err, windows.ERROR_OBJECT_ALREADY_EXISTS) {
			if p.Addr().Is6() {
				r.noV6 = true
				r.logf("ostun: adding %s: %v; mesh IPv6 addresses are not used", p, err)
				addrs, routes = only4(addrs), only4(routes)
				break
			}
			return fmt.Errorf("ostun: adding %s: %w", p, err)
		}
	}
	r.addrs = addrs

	add, del = diff(r.routes, routes)
	for _, p := range del {
		if err := r.luid.DeleteRoute(p, unspecified(p)); err != nil {
			r.logf("ostun: removing route %s: %v", p, err)
		}
	}
	var firstErr error
	kept := without(routes, add)
	for _, p := range add {
		err := r.luid.AddRoute(p, unspecified(p), 0)
		if err != nil && !errors.Is(err, windows.ERROR_OBJECT_ALREADY_EXISTS) {
			if firstErr == nil {
				firstErr = fmt.Errorf("ostun: adding route %s: %w", p, err)
			}
			continue
		}
		kept = append(kept, p)
	}
	r.routes = normalize(kept)
	return firstErr
}

// Close does nothing: Windows drops the addresses and routes with the
// adapter.
func (r *windowsRouter) Close() error { return nil }

func unspecified(p netip.Prefix) netip.Addr {
	if p.Addr().Is4() {
		return netip.IPv4Unspecified()
	}
	return netip.IPv6Unspecified()
}

// adapterGUID derives a stable adapter GUID from the interface name.
func adapterGUID(name string) windows.GUID {
	h := sha256.Sum256([]byte("uzakekran-mesh-adapter:" + strings.ToLower(name)))
	var g windows.GUID
	g.Data1 = uint32(h[0])<<24 | uint32(h[1])<<16 | uint32(h[2])<<8 | uint32(h[3])
	g.Data2 = uint16(h[4])<<8 | uint16(h[5])
	g.Data3 = (uint16(h[6])<<8|uint16(h[7]))&0x0fff | 0x5000 // version 5 style
	copy(g.Data4[:], h[8:16])
	g.Data4[0] = g.Data4[0]&0x3f | 0x80 // RFC 4122 variant
	return g
}

// firewallRules adds (or replaces) this adapter's Windows firewall rules:
// inbound UDP to meshd.exe (direct WireGuard paths between peers) and ICMP
// echo on the mesh adapter (ping, for diagnosis) always; with all, also every
// inbound connection on the mesh adapter (meshd's packet filter has already
// applied the mesh ACL to what arrives there). Without all, Windows treats
// the adapter as an unidentified (public) network: only services the
// firewall allows there are reachable from the mesh.
func firewallRules(ifname string, all bool) error {
	if strings.ContainsAny(ifname, "'\"`$;") {
		return fmt.Errorf("interface name %q not allowed in a firewall rule", ifname)
	}
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	if strings.ContainsAny(exe, "'`$;") {
		return fmt.Errorf("meshd path %q not allowed in a firewall rule", exe)
	}
	script := fmt.Sprintf(
		"$ErrorActionPreference='Stop';"+
			"foreach ($n in @('UzakEkran-Mesh-In-%[1]s','UzakEkran-Mesh-UDP-%[1]s','UzakEkran-Mesh-ICMP4-%[1]s','UzakEkran-Mesh-ICMP6-%[1]s')) { Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule };"+
			"New-NetFirewallRule -Name 'UzakEkran-Mesh-UDP-%[1]s' -DisplayName 'Uzak Ekran Mesh %[1]s (WireGuard UDP)' "+
			"-Direction Inbound -Program '%[2]s' -Protocol UDP -Action Allow -Profile Any | Out-Null;"+
			"New-NetFirewallRule -Name 'UzakEkran-Mesh-ICMP4-%[1]s' -DisplayName 'Uzak Ekran Mesh %[1]s (ping)' "+
			"-Direction Inbound -InterfaceAlias '%[1]s' -Protocol ICMPv4 -IcmpType 8 -Action Allow -Profile Any | Out-Null;"+
			"New-NetFirewallRule -Name 'UzakEkran-Mesh-ICMP6-%[1]s' -DisplayName 'Uzak Ekran Mesh %[1]s (ping IPv6)' "+
			"-Direction Inbound -InterfaceAlias '%[1]s' -Protocol ICMPv6 -IcmpType 128 -Action Allow -Profile Any | Out-Null", ifname, exe)
	if all {
		script += fmt.Sprintf(";New-NetFirewallRule -Name 'UzakEkran-Mesh-In-%[1]s' -DisplayName 'Uzak Ekran Mesh %[1]s (gelen)' "+
			"-Description 'meshd: mesh ACL meshd paket filtresinde uygulanir' "+
			"-Direction Inbound -InterfaceAlias '%[1]s' -Action Allow -Profile Any | Out-Null", ifname)
	}
	// Full path: meshd usually runs as SYSTEM, and PATH must not pick the shell.
	ps := filepath.Join(os.Getenv("SystemRoot"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
	if os.Getenv("SystemRoot") == "" {
		ps = `C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe`
	}
	cmd := exec.Command(ps, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("%v: %s", err, strings.TrimSpace(string(out)))
	}
	return nil
}
