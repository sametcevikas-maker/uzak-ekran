// Package config loads meshd's JSON configuration.
package config

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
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
	// TUN selects the network stack: "userspace" runs it inside meshd
	// (no TUN device, no administrator rights).
	TUN string `json:"tun"`

	DERPURL      string   `json:"derp_url"`
	DERPInsecure bool     `json:"derp_insecure"`
	STUNServers  []string `json:"stun_servers"`

	// StatusAddr is the local HTTP API (status, ping); empty disables it.
	StatusAddr string `json:"status_addr"`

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
	if c.TUN != "userspace" {
		return nil, fmt.Errorf("tun %q is not supported by this build (use \"userspace\")", c.TUN)
	}
	if len(c.Addresses) == 0 {
		return nil, errors.New("addresses: at least one mesh address is required")
	}
	if c.DERPURL == "" {
		return nil, errors.New("derp_url is required (peers find each other through DERP)")
	}
	return &c, nil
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
