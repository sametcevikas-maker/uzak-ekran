package config

import (
	"os"
	"path/filepath"
	"testing"
)

func clearEnv(t *testing.T) {
	t.Setenv("UZEK_DERP_VERIFY_KEY", "")
	t.Setenv("UZEK_CONTROL_URL", "")
}

func writeFile(t *testing.T, body string) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), "derp.yaml")
	if err := os.WriteFile(p, []byte(body), 0o600); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestMissingFileGivesDefaults(t *testing.T) {
	clearEnv(t)
	cfg, err := Load(filepath.Join(t.TempDir(), "none.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	want := Default()
	if cfg.Server != want.Server || cfg.TLS != want.TLS || cfg.Region != want.Region ||
		cfg.STUN != want.STUN || cfg.Metrics != want.Metrics || cfg.VerifyClients {
		t.Fatalf("got %+v, want defaults %+v", cfg, want)
	}
}

func TestMissingFileStillReadsEnv(t *testing.T) {
	clearEnv(t)
	t.Setenv("UZEK_DERP_VERIFY_KEY", "secret")
	t.Setenv("UZEK_CONTROL_URL", "http://control:8080")
	cfg, err := Load(filepath.Join(t.TempDir(), "none.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	if cfg.VerifyKey != "secret" || cfg.ControlURL != "http://control:8080" || !cfg.VerifyClients {
		t.Fatalf("env not applied: %+v", cfg)
	}
}

func TestFullFile(t *testing.T) {
	clearEnv(t)
	p := writeFile(t, `
server:
  http_addr: ":9443"
tls:
  mode: "off"
  cert_file: /c.pem
  key_file: /k.pem
  cert_dir: /certs
region:
  id: 7
  code: ist
  name: Istanbul
stun: ":13478"
private_key: abc
private_key_file: /state/derp.key
verify_clients: true
control_url: http://cp:8080
verify_key: from-file
metrics:
  enabled: false
  port: 9999
`)
	cfg, err := Load(p)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Server.HTTPAddr != ":9443" || cfg.TLS.Mode != "off" || cfg.TLS.CertFile != "/c.pem" ||
		cfg.TLS.KeyFile != "/k.pem" || cfg.TLS.CertDir != "/certs" ||
		cfg.Region != (RegionConfig{ID: 7, Code: "ist", Name: "Istanbul"}) || cfg.STUN != ":13478" ||
		cfg.PrivateKey != "abc" || cfg.PrivateKeyFile != "/state/derp.key" || !cfg.VerifyClients ||
		cfg.ControlURL != "http://cp:8080" || cfg.VerifyKey != "from-file" ||
		cfg.Metrics != (MetricsConfig{Enabled: false, Port: 9999}) {
		t.Fatalf("got %+v", cfg)
	}
}

func TestPartialFileFillsDefaults(t *testing.T) {
	clearEnv(t)
	cfg, err := Load(writeFile(t, "region:\n  name: Somewhere\n"))
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Server.HTTPAddr != ":8081" || cfg.TLS.Mode != "manual" || cfg.Region.ID != 1 ||
		cfg.Region.Code != "fra" || cfg.Region.Name != "Somewhere" || cfg.STUN != ":3478" || cfg.Metrics.Port != 9091 {
		t.Fatalf("defaults not filled: %+v", cfg)
	}
	if cfg.VerifyClients {
		t.Fatal("verification turned on without a key")
	}
}

func TestEnvOverridesFile(t *testing.T) {
	clearEnv(t)
	p := writeFile(t, "verify_key: from-file\ncontrol_url: http://file\n")

	cfg, err := Load(p)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.VerifyKey != "from-file" || !cfg.VerifyClients {
		t.Fatalf("a verify key in the file must turn verification on: %+v", cfg)
	}

	t.Setenv("UZEK_DERP_VERIFY_KEY", "from-env")
	t.Setenv("UZEK_CONTROL_URL", "http://env")
	cfg, err = Load(p)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.VerifyKey != "from-env" || cfg.ControlURL != "http://env" {
		t.Fatalf("env did not override the file: %+v", cfg)
	}
}

func TestBadFiles(t *testing.T) {
	clearEnv(t)
	if _, err := Load(writeFile(t, "server: [unclosed\n")); err == nil {
		t.Error("broken YAML accepted")
	}
	if _, err := Load(writeFile(t, "region:\n  id: not-a-number\n")); err == nil {
		t.Error("wrong type accepted")
	}
	if _, err := Load(t.TempDir()); err == nil {
		t.Error("a directory accepted as the config file")
	}
}
