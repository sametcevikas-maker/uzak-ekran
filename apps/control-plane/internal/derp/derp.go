package derp

import (
	"slices"

	"go.uber.org/zap"
	"uzek.local/control-plane/internal/config"
)

type MapManager struct {
	config config.DERPConfig
	log    *zap.SugaredLogger
}

func NewMapManager(cfg config.DERPConfig, log *zap.SugaredLogger) *MapManager {
	return &MapManager{
		config: cfg,
		log:    log,
	}
}

func (m *MapManager) GetMap() *Map {
	regions := make([]*Region, len(m.config.Regions))
	for i, r := range m.config.Regions {
		nodes := make([]*Node, len(r.Nodes))
		for j, n := range r.Nodes {
			nodes[j] = &Node{
				Name:     n.Name,
				HostName: n.HostName,
				IPv4:     n.IPv4,
				IPv6:     n.IPv6,
				Insecure: n.Insecure,
			}
		}
		regions[i] = &Region{
			RegionID:   r.RegionID,
			RegionCode: r.RegionCode,
			RegionName: r.RegionName,
			Nodes:      nodes,
		}
	}
	// Clone STUNServers to avoid returning a reference to the internal config slice
	stunServers := slices.Clone(m.config.STUNServers)
	if stunServers == nil {
		stunServers = []string{}
	}
	return &Map{
		Regions:       regions,
		DefaultRegion: m.config.DefaultRegion,
		STUNServers:   stunServers,
	}
}

type Map struct {
	Regions       []*Region `json:"regions"`
	DefaultRegion string    `json:"default_region"`
	STUNServers   []string  `json:"stun_servers"`
}

type Region struct {
	RegionID   int     `json:"region_id"`
	RegionCode string  `json:"region_code"`
	RegionName string  `json:"region_name"`
	Nodes      []*Node `json:"nodes"`
}

type Node struct {
	Name     string `json:"name"`
	HostName string `json:"hostname"`
	IPv4     string `json:"ipv4"`
	IPv6     string `json:"ipv6"`
	Insecure bool   `json:"insecure"`
}
