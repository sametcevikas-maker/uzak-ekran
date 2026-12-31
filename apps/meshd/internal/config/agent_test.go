package config

import (
	"os"
	"path/filepath"
	"testing"
)

// The Windows agent (apps/agent-windows/src/UzakEkran.Agent.Mesh/MeshdConfigFile.cs)
// writes this shape; Load must accept every key it writes.
func TestLoadAgentWrittenConfig(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "meshd.json")
	body := `{
  "state_dir": "` + filepath.ToSlash(dir) + `",
  "control_url": "https://control.example.com",
  "token_file": "` + filepath.ToSlash(filepath.Join(dir, "node.token")) + `",
  "tun": "UzakMesh",
  "windows_firewall": true,
  "windows_firewall_app": "C:\\Program Files\\UzakEkran\\UzakEkran.Agent.exe",
  "status_addr": "127.0.0.1:41112",
  "listen_port": 0,
  "hostname": "PC1",
  "derp_url": "wss://derp.example.com/derp",
  "derp_insecure": true
}`
	if err := os.WriteFile(path, []byte(body), 0o600); err != nil {
		t.Fatal(err)
	}
	c, err := Load(path)
	if err != nil {
		t.Fatal(err)
	}
	if c.Userspace() || c.TUN != "UzakMesh" || !*c.WindowsFirewall || c.WindowsFirewallApp != `C:\Program Files\UzakEkran\UzakEkran.Agent.exe` || c.TokenFile == "" || c.Hostname != "PC1" {
		t.Fatalf("unexpected config: %+v", c)
	}
}

func TestWindowsFirewallDefaultsOff(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "meshd.json")
	body := `{"state_dir": "` + filepath.ToSlash(dir) + `", "control_url": "https://control.example.com"}`
	if err := os.WriteFile(path, []byte(body), 0o600); err != nil {
		t.Fatal(err)
	}
	c, err := Load(path)
	if err != nil {
		t.Fatal(err)
	}
	if *c.WindowsFirewall {
		t.Fatal("windows_firewall must default to false")
	}
}

func TestTUNNames(t *testing.T) {
	for _, ok := range []string{"userspace", "UzakMesh", "uzakmesh0", "utun", "mesh-1.a_b"} {
		if err := checkTUNName(ok); err != nil {
			t.Errorf("%q: %v", ok, err)
		}
	}
	for _, bad := range []string{"bad name", "a'b", "averyveryverylongname", "x;y"} {
		if checkTUNName(bad) == nil {
			t.Errorf("%q accepted", bad)
		}
	}
}

func TestPrepareStateDir(t *testing.T) {
	c := &Config{StateDir: filepath.Join(t.TempDir(), "state")}
	if err := c.PrepareStateDir(); err != nil {
		t.Fatal(err)
	}
	st, err := os.Stat(c.StateDir)
	if err != nil {
		t.Fatal(err)
	}
	if st.Mode().Perm()&0o077 != 0 && os.PathSeparator == '/' {
		t.Fatalf("state dir mode %v", st.Mode().Perm())
	}
}
