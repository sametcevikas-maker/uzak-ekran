package derp

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/config"
)

func TestGetMapHandler(t *testing.T) {
	gin.SetMode(gin.TestMode)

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
				},
			},
		},
	}

	m := NewMapManager(cfg, nil)
	handler := GetMapHandler(m)

	w := httptest.NewRecorder()
	req, _ := http.NewRequest(http.MethodGet, "/api/v1/derp/map", nil)
	c, _ := gin.CreateTestContext(w)
	c.Request = req
	handler(c)

	if w.Code != http.StatusOK {
		t.Fatalf("status = %d, want %d", w.Code, http.StatusOK)
	}

	var resp map[string]any
	if err := json.NewDecoder(bytes.NewReader(w.Body.Bytes())).Decode(&resp); err != nil {
		t.Fatalf("decode failed: %v", err)
	}

	regions := resp["regions"].([]any)
	if len(regions) != 1 {
		t.Fatalf("regions length = %d, want 1", len(regions))
	}
	r := regions[0].(map[string]any)
	if r["region_id"] != float64(1) {
		t.Fatalf("region_id = %v, want 1", r["region_id"])
	}
	if r["region_code"] != "fra" {
		t.Fatalf("region_code = %v, want 'fra'", r["region_code"])
	}
	if r["region_name"] != "Frankfurt" {
		t.Fatalf("region_name = %v, want 'Frankfurt'", r["region_name"])
	}

	nodes := r["nodes"].([]any)
	if len(nodes) != 1 {
		t.Fatalf("nodes length = %d, want 1", len(nodes))
	}
	n := nodes[0].(map[string]any)
	if n["name"] != "fra-1" {
		t.Fatalf("node name = %v, want 'fra-1'", n["name"])
	}
	if n["hostname"] != "derp-fra-1.example.com" {
		t.Fatalf("node hostname = %v, want 'derp-fra-1.example.com'", n["hostname"])
	}
	if n["ipv4"] != "10.0.1.1" {
		t.Fatalf("node ipv4 = %v, want '10.0.1.1'", n["ipv4"])
	}
	if n["ipv6"] != "2001:db8::1" {
		t.Fatalf("node ipv6 = %v, want '2001:db8::1'", n["ipv6"])
	}
	if n["insecure"] != false {
		t.Fatalf("node insecure = %v, want false", n["insecure"])
	}

	if resp["default_region"] != "fra" {
		t.Fatalf("default_region = %v, want 'fra'", resp["default_region"])
	}

	stunServers := resp["stun_servers"].([]any)
	if len(stunServers) != 2 {
		t.Fatalf("stun_servers length = %d, want 2", len(stunServers))
	}
	if stunServers[0] != "stun1.example.com:19302" || stunServers[1] != "stun2.example.com:19302" {
		t.Fatalf("stun_servers = %v, want [stun1.example.com:19302 stun2.example.com:19302]", stunServers)
	}
}
