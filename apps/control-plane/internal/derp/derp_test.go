package derp

import (
	"testing"

	"uzek.local/control-plane/internal/config"
)

func TestGetMap_STUNServersNotCopied(t *testing.T) {
	// This test demonstrates the bug: GetMap returns STUNServers without cloning
	cfg := config.DERPConfig{
		DefaultRegion: "fra",
		STUNServers:   []string{"stun1.example.com:19302", "stun2.example.com:19302"},
		Regions: []config.DERPRegion{
			{
				RegionID:   1,
				RegionCode: "fra",
				RegionName: "Frankfurt",
				Nodes: []config.DERPNode{
					{Name: "fra-1", HostName: "derp-fra-1.example.com", IPv4: "10.0.1.1"},
				},
			},
		},
	}

	m := NewMapManager(cfg, nil)

	// First call
	map1 := m.GetMap()
	if len(map1.STUNServers) != 2 {
		t.Fatalf("STUNServers length = %d, want 2", len(map1.STUNServers))
	}

	// Modify the returned slice
	map1.STUNServers[0] = "modified.example.com:19302"

	// Second call - should NOT be affected by the modification
	map2 := m.GetMap()
	if map2.STUNServers[0] == "modified.example.com:19302" {
		t.Fatal("GetMap() returns the same STUNServers slice (not cloned); modifying returned slice affects internal config")
	}
	if map2.STUNServers[0] != "stun1.example.com:19302" {
		t.Fatalf("STUNServers[0] = %q, want %q", map2.STUNServers[0], "stun1.example.com:19302")
	}
}

func TestGetMap_TwoRegions(t *testing.T) {
	cfg := config.DERPConfig{
		DefaultRegion: "fra",
		STUNServers:   []string{"stun1.example.com:19302", "stun2.example.com:19302"},
		Regions: []config.DERPRegion{
			{
				RegionID:   1,
				RegionCode: "fra",
				RegionName: "Frankfurt",
				Nodes: []config.DERPNode{
					{Name: "fra-1", HostName: "derp-fra-1.example.com", IPv4: "10.0.1.1", IPv6: "2001:db8::1", Insecure: false},
					{Name: "fra-2", HostName: "derp-fra-2.example.com", IPv4: "10.0.1.2", Insecure: true},
				},
			},
			{
				RegionID:   2,
				RegionCode: "sin",
				RegionName: "Singapore",
				Nodes: []config.DERPNode{
					{Name: "sin-1", HostName: "derp-sin-1.example.com", IPv4: "10.0.2.1", Insecure: false},
					{Name: "sin-2", HostName: "derp-sin-2.example.com", IPv4: "10.0.2.2", IPv6: "2001:db8::2", Insecure: false},
				},
			},
		},
	}

	m := NewMapManager(cfg, nil)
	result := m.GetMap()

	if len(result.Regions) != 2 {
		t.Fatalf("Regions length = %d, want 2", len(result.Regions))
	}

	// Check first region
	r1 := result.Regions[0]
	if r1.RegionID != 1 {
		t.Fatalf("Region[0].RegionID = %d, want 1", r1.RegionID)
	}
	if r1.RegionCode != "fra" {
		t.Fatalf("Region[0].RegionCode = %q, want 'fra'", r1.RegionCode)
	}
	if r1.RegionName != "Frankfurt" {
		t.Fatalf("Region[0].RegionName = %q, want 'Frankfurt'", r1.RegionName)
	}
	if len(r1.Nodes) != 2 {
		t.Fatalf("Region[0].Nodes length = %d, want 2", len(r1.Nodes))
	}
	if r1.Nodes[0].Name != "fra-1" || r1.Nodes[0].HostName != "derp-fra-1.example.com" || r1.Nodes[0].IPv4 != "10.0.1.1" || r1.Nodes[0].IPv6 != "2001:db8::1" || r1.Nodes[0].Insecure != false {
		t.Fatalf("Region[0].Nodes[0] = %+v", r1.Nodes[0])
	}
	if r1.Nodes[1].Name != "fra-2" || r1.Nodes[1].HostName != "derp-fra-2.example.com" || r1.Nodes[1].IPv4 != "10.0.1.2" || r1.Nodes[1].Insecure != true {
		t.Fatalf("Region[0].Nodes[1] = %+v", r1.Nodes[1])
	}

	// Check second region
	r2 := result.Regions[1]
	if r2.RegionID != 2 {
		t.Fatalf("Region[1].RegionID = %d, want 2", r2.RegionID)
	}
	if r2.RegionCode != "sin" {
		t.Fatalf("Region[1].RegionCode = %q, want 'sin'", r2.RegionCode)
	}
	if r2.RegionName != "Singapore" {
		t.Fatalf("Region[1].RegionName = %q, want 'Singapore'", r2.RegionName)
	}
	if len(r2.Nodes) != 2 {
		t.Fatalf("Region[1].Nodes length = %d, want 2", len(r2.Nodes))
	}
	if r2.Nodes[0].Name != "sin-1" || r2.Nodes[0].HostName != "derp-sin-1.example.com" || r2.Nodes[0].IPv4 != "10.0.2.1" || r2.Nodes[0].Insecure != false {
		t.Fatalf("Region[1].Nodes[0] = %+v", r2.Nodes[0])
	}
	if r2.Nodes[1].Name != "sin-2" || r2.Nodes[1].HostName != "derp-sin-2.example.com" || r2.Nodes[1].IPv4 != "10.0.2.2" || r2.Nodes[1].IPv6 != "2001:db8::2" || r2.Nodes[1].Insecure != false {
		t.Fatalf("Region[1].Nodes[1] = %+v", r2.Nodes[1])
	}

	if result.DefaultRegion != "fra" {
		t.Fatalf("DefaultRegion = %q, want 'fra'", result.DefaultRegion)
	}
	if len(result.STUNServers) != 2 {
		t.Fatalf("STUNServers length = %d, want 2", len(result.STUNServers))
	}
	if result.STUNServers[0] != "stun1.example.com:19302" || result.STUNServers[1] != "stun2.example.com:19302" {
		t.Fatalf("STUNServers = %v, want [stun1.example.com:19302 stun2.example.com:19302]", result.STUNServers)
	}
}

func TestGetMap_EmptyConfig(t *testing.T) {
	cfg := config.DERPConfig{}
	m := NewMapManager(cfg, nil)
	result := m.GetMap()

	if result.Regions == nil {
		t.Fatal("Regions should not be nil, should be empty slice")
	}
	if len(result.Regions) != 0 {
		t.Fatalf("Regions length = %d, want 0", len(result.Regions))
	}
	if result.DefaultRegion != "" {
		t.Fatalf("DefaultRegion = %q, want empty string", result.DefaultRegion)
	}
	if result.STUNServers == nil {
		t.Fatal("STUNServers should not be nil, should be empty slice")
	}
	if len(result.STUNServers) != 0 {
		t.Fatalf("STUNServers length = %d, want 0", len(result.STUNServers))
	}
}
