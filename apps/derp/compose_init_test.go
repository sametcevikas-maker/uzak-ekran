package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"gopkg.in/yaml.v3"
)

// TestComposeInitForHTTPSHealthchecks guards a production incident: derp's
// compose health check runs `wget https://...`, and Alpine's busybox wget
// starts an `ssl_client` helper for HTTPS. When wget exits, the helper is
// re-parented to PID 1. The derp binary never wait()s for children, so every
// 30 s check left a zombie behind (~2,500 a day) until the container's PID
// limit stopped Docker from starting new processes. Running the container
// with `init: true` puts a reaping init in front of derp.
//
// The test fails for any service whose health check uses https:// but has no
// `init: true`.
func TestComposeInitForHTTPSHealthchecks(t *testing.T) {
	path := filepath.Join("..", "..", "infra", "docker", "docker-compose.yml")
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Skipf("compose file not available from this checkout: %v", err)
	}
	var compose struct {
		Services map[string]struct {
			Init        bool `yaml:"init"`
			Healthcheck struct {
				Test []string `yaml:"test"`
			} `yaml:"healthcheck"`
		} `yaml:"services"`
	}
	if err := yaml.Unmarshal(raw, &compose); err != nil {
		t.Fatalf("parsing %s: %v", path, err)
	}
	svc, ok := compose.Services["derp"]
	if !ok {
		t.Fatal("derp service not found in the compose file")
	}
	if !strings.Contains(strings.Join(svc.Healthcheck.Test, " "), "https://") {
		t.Log("derp health check no longer uses https; the init requirement below is only needed while it does")
	}
	checked := 0
	for name, s := range compose.Services {
		if !strings.Contains(strings.Join(s.Healthcheck.Test, " "), "https://") {
			continue
		}
		checked++
		if !s.Init {
			t.Errorf("service %q health-checks over https but has no `init: true`: its helper processes would pile up as zombies under PID 1", name)
		}
	}
	if checked == 0 {
		t.Log("no service health-checks over https; nothing to enforce")
	}
}
