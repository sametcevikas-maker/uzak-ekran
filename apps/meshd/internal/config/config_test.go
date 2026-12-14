package config

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func TestExcludeInterfacesDefaults(t *testing.T) {
	// Test nil -> defaults
	cfg := &Config{ExcludeInterfaces: nil}
	patterns := cfg.GetExcludeInterfaces()
	if patterns == nil {
		t.Fatal("nil config should return default patterns, not nil")
	}
	if len(patterns) == 0 {
		t.Fatal("nil config should return default patterns, not empty")
	}
	// Check OS-specific defaults
	if runtime.GOOS == "windows" {
		foundWSL := false
		foundDefaultSwitch := false
		foundDockerNAT := false
		for _, p := range patterns {
			if strings.Contains(p, "WSL") {
				foundWSL = true
			}
			if strings.Contains(p, "Default Switch") {
				foundDefaultSwitch = true
			}
			if strings.Contains(p, "DockerNAT") {
				foundDockerNAT = true
			}
		}
		if !foundWSL {
			t.Errorf("Windows defaults should contain WSL pattern, got %v", patterns)
		}
		if !foundDefaultSwitch {
			t.Errorf("Windows defaults should contain Default Switch pattern, got %v", patterns)
		}
		if !foundDockerNAT {
			t.Errorf("Windows defaults should contain DockerNAT pattern, got %v", patterns)
		}
	} else {
		foundDocker := false
		foundBr := false
		foundVeth := false
		for _, p := range patterns {
			if strings.Contains(p, "docker") {
				foundDocker = true
			}
			if strings.Contains(p, "br-") {
				foundBr = true
			}
			if strings.Contains(p, "veth") {
				foundVeth = true
			}
		}
		if !foundDocker {
			t.Errorf("Linux defaults should contain docker pattern, got %v", patterns)
		}
		if !foundBr {
			t.Errorf("Linux defaults should contain br- pattern, got %v", patterns)
		}
		if !foundVeth {
			t.Errorf("Linux defaults should contain veth pattern, got %v", patterns)
		}
	}
}

func TestExcludeInterfacesEmptySlice(t *testing.T) {
	// Test empty slice -> no exclusion (nil)
	cfg := &Config{ExcludeInterfaces: []string{}}
	patterns := cfg.GetExcludeInterfaces()
	if patterns != nil {
		t.Errorf("empty slice should return nil (no exclusion), got %v", patterns)
	}
}

func TestExcludeInterfacesCustomPatterns(t *testing.T) {
	// Test custom patterns override defaults
	cfg := &Config{ExcludeInterfaces: []string{"custom*", "test*"}}
	patterns := cfg.GetExcludeInterfaces()
	if len(patterns) != 2 {
		t.Errorf("expected 2 patterns, got %d: %v", len(patterns), patterns)
	}
	if patterns[0] != "custom*" || patterns[1] != "test*" {
		t.Errorf("custom patterns not preserved: %v", patterns)
	}
}

func TestLoadConfigWithExcludeInterfaces(t *testing.T) {
	tmpDir := t.TempDir()

	// Test with custom patterns - use forward slashes for JSON path
	configYAML := `{
		"state_dir": "` + filepath.ToSlash(tmpDir) + `",
		"listen_port": 41641,
		"addresses": ["100.64.0.1/32"],
		"derp_url": "ws://127.0.0.1:8081/derp",
		"stun_servers": ["127.0.0.1:3478"],
		"exclude_interfaces": ["custom*", "test*"]
	}`
	configPath := filepath.Join(tmpDir, "config.json")
	if err := os.WriteFile(configPath, []byte(configYAML), 0o600); err != nil {
		t.Fatal(err)
	}

	cfg, err := Load(configPath)
	if err != nil {
		t.Fatal(err)
	}

	patterns := cfg.GetExcludeInterfaces()
	if len(patterns) != 2 || patterns[0] != "custom*" || patterns[1] != "test*" {
		t.Errorf("config not loaded correctly: %v", patterns)
	}
}

func TestLoadConfigWithoutExcludeInterfaces(t *testing.T) {
	tmpDir := t.TempDir()

	// Test without exclude_interfaces field (nil -> defaults)
	configYAML := `{
		"state_dir": "` + filepath.ToSlash(tmpDir) + `",
		"listen_port": 41641,
		"addresses": ["100.64.0.1/32"],
		"derp_url": "ws://127.0.0.1:8081/derp",
		"stun_servers": ["127.0.0.1:3478"]
	}`
	configPath := filepath.Join(tmpDir, "config.json")
	if err := os.WriteFile(configPath, []byte(configYAML), 0o600); err != nil {
		t.Fatal(err)
	}

	cfg, err := Load(configPath)
	if err != nil {
		t.Fatal(err)
	}

	patterns := cfg.GetExcludeInterfaces()
	if patterns == nil || len(patterns) == 0 {
		t.Errorf("missing exclude_interfaces should use defaults: %v", patterns)
	}
}

func TestLoadConfigWithEmptyExcludeInterfaces(t *testing.T) {
	tmpDir := t.TempDir()

	// Test with empty exclude_interfaces array (disables exclusion)
	configYAML := `{
		"state_dir": "` + filepath.ToSlash(tmpDir) + `",
		"listen_port": 41641,
		"addresses": ["100.64.0.1/32"],
		"derp_url": "ws://127.0.0.1:8081/derp",
		"stun_servers": ["127.0.0.1:3478"],
		"exclude_interfaces": []
	}`
	configPath := filepath.Join(tmpDir, "config.json")
	if err := os.WriteFile(configPath, []byte(configYAML), 0o600); err != nil {
		t.Fatal(err)
	}

	cfg, err := Load(configPath)
	if err != nil {
		t.Fatal(err)
	}

	patterns := cfg.GetExcludeInterfaces()
	if patterns != nil {
		t.Errorf("empty exclude_interfaces should disable exclusion (nil), got %v", patterns)
	}
}
