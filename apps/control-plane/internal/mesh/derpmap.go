package mesh

import (
	"net"
	"strings"

	"uzek.local/control-plane/internal/config"
)

// DERPMapFromConfig converts the configured relays. A node without url
// gets wss://<hostname>/derp; without stun, <hostname>:3478.
func DERPMapFromConfig(cfg config.DERPConfig) *DERPMap {
	m := &DERPMap{STUNServers: append([]string(nil), cfg.STUNServers...)}
	for _, r := range cfg.Regions {
		region := DERPRegion{RegionID: r.RegionID, RegionCode: r.RegionCode, RegionName: r.RegionName}
		for _, n := range r.Nodes {
			host := n.HostName
			if host == "" {
				host = n.IPv4
			}
			url := n.URL
			if url == "" && host != "" {
				url = "wss://" + host + "/derp"
			}
			stun := n.STUN
			if stun == "" && host != "" {
				stun = net.JoinHostPort(host, "3478")
			}
			if url == "" {
				continue
			}
			region.Nodes = append(region.Nodes, DERPNode{
				Name:      n.Name,
				URL:       url,
				STUN:      stun,
				PublicKey: n.PublicKey,
				Insecure:  n.Insecure,
			})
		}
		if len(region.Nodes) == 0 {
			continue
		}
		// The default region, or else the first one with a relay.
		if m.HomeRegion == 0 || strings.EqualFold(r.RegionCode, cfg.DefaultRegion) {
			m.HomeRegion = r.RegionID
		}
		m.Regions = append(m.Regions, region)
	}
	return m
}
