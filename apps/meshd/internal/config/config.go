// Package config loads meshd's JSON configuration.
package config

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"runtime"
	"strings"

	"uzek.local/derp/key"
)

// Config is meshd's configuration file.
type Config struct {
	// StateDir holds generated keys when PrivateKey/DiscoKey are empty.
	StateDir   string `json:"state_dir"`
	PrivateKey string `json:"private_key"`
	DiscoKey   string `json:"disco_key"`
	// ListenPort is the UDP port for WireGuard and discovery (0: random).
	ListenPort uint16 `json:"listen_port"`
	// Addresses are this node's mesh addresses, e.g. "100.64.0.1/32".
	Addresses []string `json:"addresses"`
	MTU       int      `json:"mtu"`
	// TUN selects the network stack: "userspace" runs it inside meshd (no
	// TUN device, no administrator rights; only meshd's /ping reaches the
	// mesh); any other value is the name of a system TUN device ("UzakMesh"
	// on Windows, "uzakmesh0" on Linux; macOS picks a utunN) that the whole
	// machine uses. A TUN device needs administrator (root) rights.
	TUN string `json:"tun"`
	// WindowsFirewall adds a Windows firewall rule that lets every inbound
	// connection in on the TUN device (default false: only ping, meshd's own
	// UDP and WindowsFirewallApp are let in, other services follow the
	// firewall's rules for public networks; the mesh ACL is applied by
	// meshd's packet filter either way).
	WindowsFirewall *bool `json:"windows_firewall"`
	// WindowsFirewallApp is the full path of a program whose UDP is let in on
	// the TUN device: the Windows agent, whose remote screen a peer that the
	// agent cannot reach first (a phone) otherwise never gets.
	WindowsFirewallApp string `json:"windows_firewall_app"`

	DERPURL      string   `json:"derp_url"`
	DERPInsecure bool     `json:"derp_insecure"`
	STUNServers  []string `json:"stun_servers"`

	// ExcludeInterfaces is a list of interface name patterns (case-insensitive,
	// * wildcard) whose addresses should not be advertised as candidates.
	// Default patterns (when nil): docker*, br-*, veth*, virbr*, cni*, flannel*
	// on Linux; vEthernet (WSL*, vEthernet (Default Switch), vEthernet (DockerNAT)
	// on Windows. Empty list [] disables exclusion; nil uses defaults.
	ExcludeInterfaces []string `json:"exclude_interfaces"`

	// StatusAddr is the local HTTP API (status, ping); empty disables it.
	StatusAddr string `json:"status_addr"`

	// ControlURL is the control plane's base URL (for example
	// https://control.example.com). With it, addresses and peers come from
	// the control plane and Addresses/Peers must be empty.
	ControlURL string `json:"control_url"`
	// EnrollmentKey is sent when meshd registers itself: a one-time key
	// from the panel, or the control plane's shared key
	// (UZEK_ENROLLMENT_KEY overrides it).
	EnrollmentKey string `json:"enrollment_key"`
	// TokenFile, when set, holds a node token written by the Windows agent;
	// meshd then does not register itself.
	TokenFile string `json:"token_file"`
	// PhonePort is the UDP port for phones that use the WireGuard app
	// (default 51820). It is open only while this node serves a phone
	// ("meshctl telefon ekle").
	PhonePort uint16 `json:"phone_port"`
	// Hostname reported to the control plane (default: the OS hostname).
	Hostname string `json:"hostname"`

	Peers []PeerConfig `json:"peers"`
}

// PeerConfig is a statically configured peer.
type PeerConfig struct {
	Name       string   `json:"name"`
	PublicKey  string   `json:"public_key"`
	DiscoKey   string   `json:"disco_key"`
	AllowedIPs []string `json:"allowed_ips"`
	DERPURL    string   `json:"derp_url"`
	Endpoints  []string `json:"endpoints"`
}

// Load reads and validates a configuration file.
func Load(path string) (*Config, error) {
	b, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	var c Config
	dec := json.NewDecoder(strings.NewReader(string(b)))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&c); err != nil {
		return nil, fmt.Errorf("%s: %w", path, err)
	}
	if c.TUN == "" {
		c.TUN = "userspace"
	}
	if err := checkTUNName(c.TUN); err != nil {
		return nil, err
	}
	if c.WindowsFirewall == nil {
		f := false
		c.WindowsFirewall = &f
	}
	if v := os.Getenv("UZEK_ENROLLMENT_KEY"); v != "" {
		c.EnrollmentKey = v
	}
	c.EnrollmentKey = strings.TrimSpace(c.EnrollmentKey)
	if c.Hostname == "" {
		c.Hostname, _ = os.Hostname()
	}
	if c.ControlURL != "" {
		switch {
		case len(c.Addresses) > 0 || len(c.Peers) > 0:
			return nil, errors.New("with control_url, addresses and peers come from the control plane; remove them")
		case c.StateDir == "":
			return nil, errors.New("control_url needs a state_dir (node identity and rotated keys are kept there)")
		case c.PrivateKey != "" || c.DiscoKey != "":
			return nil, errors.New("with control_url keys rotate; keep them in state_dir instead of private_key/disco_key")
		}
		return &c, nil
	}
	if len(c.Addresses) == 0 {
		return nil, errors.New("addresses: at least one mesh address is required (or set control_url)")
	}
	if c.DERPURL == "" {
		return nil, errors.New("derp_url is required (peers find each other through DERP)")
	}
	return &c, nil
}

// defaultExcludePatterns returns the default interface exclusion patterns.
func defaultExcludePatterns() []string {
	if runtime.GOOS == "windows" {
		return []string{
			"vEthernet (WSL*",
			"vEthernet (Default Switch)",
			"vEthernet (DockerNAT)",
		}
	}
	return []string{
		"docker*",
		"br-*",
		"veth*",
		"virbr*",
		"cni*",
		"flannel*",
	}
}

// GetExcludeInterfaces returns the interface exclusion patterns to use.
// If cfg.ExcludeInterfaces is nil, returns defaults.
// If cfg.ExcludeInterfaces is empty slice, returns nil (no exclusion).
// Otherwise returns the configured patterns.
func (c *Config) GetExcludeInterfaces() []string {
	if c.ExcludeInterfaces == nil {
		return defaultExcludePatterns()
	}
	if len(c.ExcludeInterfaces) == 0 {
		return nil
	}
	return c.ExcludeInterfaces
}

// Userspace reports whether meshd runs its own network stack.
func (c *Config) Userspace() bool { return c.TUN == "userspace" }

func checkTUNName(name string) error {
	if name == "userspace" {
		return nil
	}
	if len(name) > 15 {
		return fmt.Errorf("tun %q: at most 15 characters", name)
	}
	for _, r := range name {
		if !(r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9' || r == '-' || r == '_' || r == '.') {
			return fmt.Errorf("tun %q: use letters, digits, '-', '_' or '.'", name)
		}
	}
	return nil
}

// PrepareStateDir creates StateDir and limits it to this user (and, on
// Windows, SYSTEM and Administrators): it holds private keys and the node
// token.
func (c *Config) PrepareStateDir() error {
	if c.StateDir == "" {
		return nil
	}
	if err := os.MkdirAll(c.StateDir, 0o700); err != nil {
		return err
	}
	return secureDir(c.StateDir)
}

// SaveNodeKey stores a rotated node key in StateDir.
func (c *Config) SaveNodeKey(k key.Private) error { return c.saveKey("node.key", k) }

// SaveDiscoKey stores a replaced disco key in StateDir.
func (c *Config) SaveDiscoKey(k key.Private) error { return c.saveKey("disco.key", k) }

func (c *Config) saveKey(name string, k key.Private) error {
	path := filepath.Join(c.StateDir, name)
	tmp := path + ".new"
	if err := os.WriteFile(tmp, []byte(k.String()+"\n"), 0o600); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

// Prefixes parses Addresses.
func (c *Config) Prefixes() ([]netip.Prefix, error) {
	return parsePrefixes(c.Addresses)
}

func parsePrefixes(ss []string) ([]netip.Prefix, error) {
	var out []netip.Prefix
	for _, s := range ss {
		p, err := netip.ParsePrefix(s)
		if err != nil {
			a, aerr := netip.ParseAddr(s)
			if aerr != nil {
				return nil, fmt.Errorf("bad address or prefix %q", s)
			}
			p = netip.PrefixFrom(a, a.BitLen())
		}
		out = append(out, p)
	}
	return out, nil
}

// ParsedPeer is a PeerConfig with parsed fields.
type ParsedPeer struct {
	Name       string
	PublicKey  key.Public
	DiscoKey   key.Public
	AllowedIPs []netip.Prefix
	DERPURL    string
	Endpoints  []netip.AddrPort
}

// ParsePeers parses Peers.
func (c *Config) ParsePeers() ([]ParsedPeer, error) {
	var out []ParsedPeer
	for i, p := range c.Peers {
		pk, err := key.ParsePublic(p.PublicKey)
		if err != nil {
			return nil, fmt.Errorf("peers[%d].public_key: %w", i, err)
		}
		dk, err := key.ParsePublic(p.DiscoKey)
		if err != nil {
			return nil, fmt.Errorf("peers[%d].disco_key: %w", i, err)
		}
		ips, err := parsePrefixes(p.AllowedIPs)
		if err != nil {
			return nil, fmt.Errorf("peers[%d].allowed_ips: %w", i, err)
		}
		var eps []netip.AddrPort
		for _, e := range p.Endpoints {
			ap, err := netip.ParseAddrPort(e)
			if err != nil {
				return nil, fmt.Errorf("peers[%d].endpoints: %w", i, err)
			}
			eps = append(eps, ap)
		}
		out = append(out, ParsedPeer{Name: p.Name, PublicKey: pk, DiscoKey: dk, AllowedIPs: ips, DERPURL: p.DERPURL, Endpoints: eps})
	}
	return out, nil
}

// Keys returns the node and disco private keys, from the file or from
// StateDir (generated on first use).
func (c *Config) Keys() (node, disco key.Private, err error) {
	node, err = loadKey(c.PrivateKey, c.StateDir, "node.key")
	if err != nil {
		return
	}
	disco, err = loadKey(c.DiscoKey, c.StateDir, "disco.key")
	return
}

// KeyFile returns the private key kept in dir/name, generated on first use.
func KeyFile(dir, name string) (key.Private, error) { return loadKey("", dir, name) }

func loadKey(inline, dir, name string) (key.Private, error) {
	if inline != "" {
		return key.ParsePrivate(inline)
	}
	if dir == "" {
		return key.Private{}, fmt.Errorf("%s: set the key in the file or a state_dir to keep it in", name)
	}
	path := filepath.Join(dir, name)
	b, err := os.ReadFile(path)
	if err == nil {
		return key.ParsePrivate(strings.TrimSpace(string(b)))
	}
	if !os.IsNotExist(err) {
		return key.Private{}, err
	}
	k := key.NewPrivate()
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return key.Private{}, err
	}
	if err := os.WriteFile(path, []byte(k.String()+"\n"), 0o600); err != nil {
		return key.Private{}, err
	}
	return k, nil
}
