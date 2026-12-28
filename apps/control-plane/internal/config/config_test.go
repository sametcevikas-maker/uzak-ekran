package config

import (
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func TestEnrollmentMode(t *testing.T) {
	cases := []struct {
		auth AuthConfig
		db   string
		want string
	}{
		{AuthConfig{}, "", EnrollmentClosed},
		{AuthConfig{AllowOpenEnrollment: true}, "", EnrollmentOpen},
		{AuthConfig{EnrollmentKey: "0123456789abcdef"}, "", EnrollmentKeyRequired},
		// A key always wins over the development flag.
		{AuthConfig{EnrollmentKey: "0123456789abcdef", AllowOpenEnrollment: true}, "", EnrollmentKeyRequired},
		// Storage makes one-time keys possible.
		{AuthConfig{}, "uzek.db", EnrollmentOneTime},
		{AuthConfig{AllowOpenEnrollment: true}, "uzek.db", EnrollmentOpen},
		{AuthConfig{EnrollmentKey: "0123456789abcdef"}, "uzek.db", EnrollmentKeyRequired},
	}
	for _, tc := range cases {
		cfg := Config{Auth: tc.auth, Storage: StorageConfig{Path: tc.db}}
		if got := cfg.EnrollmentMode(); got != tc.want {
			t.Errorf("%+v, storage %q: mode %q, want %q", tc.auth, tc.db, got, tc.want)
		}
	}
}

func TestCheckEnrollmentKey(t *testing.T) {
	cases := map[string]string{
		"":                                    "",
		"0123456789abcdef":                    "",
		"0123456789abcde":                     "at least 16",
		"kisa":                                "at least 16",
		" 0123456789abcdef":                   "whitespace",
		"0123456789abcdef\n":                  "whitespace",
		strings.Repeat("a", 48):               "",
		"tam-uzunlukta-ama-bosluklu-anahtar ": "whitespace",
	}
	for key, want := range cases {
		err := AuthConfig{EnrollmentKey: key}.CheckEnrollmentKey()
		switch {
		case want == "" && err != nil:
			t.Errorf("%q: unexpected error %v", key, err)
		case want != "" && (err == nil || !strings.Contains(err.Error(), want)):
			t.Errorf("%q: error %v, want one containing %q", key, err, want)
		}
	}
}

// Without a config file and without UZEK_ENROLLMENT_KEY, registration is
// closed: a forgotten key must not leave enrollment open.
func TestDefaultIsClosed(t *testing.T) {
	t.Setenv("UZEK_ENROLLMENT_KEY", "")
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "")
	cfg, err := Load(filepath.Join(t.TempDir(), "yok.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	if got := cfg.EnrollmentMode(); got != EnrollmentClosed {
		t.Fatalf("default mode %q, want closed", got)
	}
}

func TestEnrollmentEnv(t *testing.T) {
	path := filepath.Join(t.TempDir(), "config.yaml")
	if err := os.WriteFile(path, []byte("auth:\n  allow_open_enrollment: true\n"), 0o600); err != nil {
		t.Fatal(err)
	}

	t.Setenv("UZEK_ENROLLMENT_KEY", "")
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "")
	cfg, err := Load(path)
	if err != nil {
		t.Fatal(err)
	}
	if !cfg.Auth.AllowOpenEnrollment || cfg.EnrollmentMode() != EnrollmentOpen {
		t.Fatalf("config file flag not read: %+v", cfg.Auth)
	}

	// The environment turns the file's flag off again.
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "false")
	if cfg, _ = Load(path); cfg.EnrollmentMode() != EnrollmentClosed {
		t.Fatalf("UZEK_ALLOW_OPEN_ENROLLMENT=false: mode %q", cfg.EnrollmentMode())
	}

	// A key from the environment (with a stray newline from a .env file)
	// requires it, open flag or not.
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "true")
	t.Setenv("UZEK_ENROLLMENT_KEY", "0123456789abcdef0123\n")
	cfg, _ = Load(path)
	if cfg.Auth.EnrollmentKey != "0123456789abcdef0123" {
		t.Fatalf("key %q not trimmed", cfg.Auth.EnrollmentKey)
	}
	if cfg.EnrollmentMode() != EnrollmentKeyRequired {
		t.Fatalf("mode %q, want key", cfg.EnrollmentMode())
	}
	if err := cfg.Auth.CheckEnrollmentKey(); err != nil {
		t.Fatal(err)
	}
}

// TestDERPSTUNEnv tests UZEK_DERP_STUN and UZEK_DERP_URL interaction.
func TestDERPSTUNEnv(t *testing.T) {
	cases := []struct {
		name       string
		configYAML string
		envURL     string
		envSTUN    string
		wantSTUN   string
		wantURL    string
		wantErr    bool
	}{
		{
			name: "only URL -> host:3478 (old behavior)",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
`,
			envURL:   "wss://derp.example.com:8081/derp",
			envSTUN:  "",
			wantSTUN: "derp.example.com:3478",
			wantURL:  "wss://derp.example.com:8081/derp",
		},
		{
			name: "config STUN port 13478 + URL -> new host:13478",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:   "wss://derp.example.com:8081/derp",
			envSTUN:  "",
			wantSTUN: "derp.example.com:13478",
			wantURL:  "wss://derp.example.com:8081/derp",
		},
		{
			name: "UZEK_DERP_STUN overrides everything",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:   "wss://derp.example.com:8081/derp",
			envSTUN:  "stun.custom.com:19302",
			wantSTUN: "stun.custom.com:19302",
			wantURL:  "wss://derp.example.com:8081/derp",
		},
		{
			name: "invalid UZEK_DERP_STUN without port fails",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:  "wss://derp.example.com:8081/derp",
			envSTUN: "invalid-no-port",
			wantErr: true,
		},
		{
			name: "UZEK_DERP_STUN port out of range fails",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:  "wss://derp.example.com:8081/derp",
			envSTUN: "stun.example.com:70000",
			wantErr: true,
		},
		{
			name: "UZEK_DERP_STUN port not a number fails",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:  "wss://derp.example.com:8081/derp",
			envSTUN: "stun.example.com:abc",
			wantErr: true,
		},
		{
			name: "UZEK_DERP_STUN without host fails",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:  "wss://derp.example.com:8081/derp",
			envSTUN: ":3478",
			wantErr: true,
		},
		{
			name: "UZEK_DERP_STUN without URL uses its host with config port",
			configYAML: `derp:
  default_region: fra
  regions:
    - region_code: fra
      nodes:
        - name: fra-1
          hostname: derp-fra-1.uzak-ekran.local
          stun: "derp-fra-1.uzak-ekran.local:13478"
`,
			envURL:   "",
			envSTUN:  "stun.custom.com:19302",
			wantSTUN: "stun.custom.com:19302",
			wantURL:  "",
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "config.yaml")
			if err := os.WriteFile(path, []byte(tc.configYAML), 0o600); err != nil {
				t.Fatal(err)
			}

			// Clear any previous env
			t.Setenv("UZEK_DERP_URL", "")
			t.Setenv("UZEK_DERP_STUN", "")

			if tc.envURL != "" {
				t.Setenv("UZEK_DERP_URL", tc.envURL)
			}
			if tc.envSTUN != "" {
				t.Setenv("UZEK_DERP_STUN", tc.envSTUN)
			}

			cfg, err := Load(path)
			if tc.wantErr {
				if err == nil {
					t.Fatalf("Load accepted UZEK_DERP_STUN=%q", tc.envSTUN)
				}
				return
			}
			if err != nil {
				t.Fatal(err)
			}

			// Find the default region's first node
			var node *DERPNode
			for i := range cfg.DERP.Regions {
				if cfg.DERP.Regions[i].RegionCode == cfg.DERP.DefaultRegion && len(cfg.DERP.Regions[i].Nodes) > 0 {
					node = &cfg.DERP.Regions[i].Nodes[0]
					break
				}
			}
			if node == nil {
				t.Fatal("default region node not found")
			}

			if tc.wantSTUN != "" && node.STUN != tc.wantSTUN {
				t.Errorf("STUN = %q, want %q", node.STUN, tc.wantSTUN)
			}
			if tc.wantURL != "" && node.URL != tc.wantURL {
				t.Errorf("URL = %q, want %q", node.URL, tc.wantURL)
			}

			// Validate STUN format if set
			if node.STUN != "" {
				if _, _, err := net.SplitHostPort(node.STUN); err != nil {
					t.Errorf("STUN %q is not valid host:port: %v", node.STUN, err)
				}
			}
		})
	}
}

func TestStoragePath(t *testing.T) {
	t.Setenv("UZEK_DB_PATH", "")
	dir := t.TempDir()
	file := filepath.Join(dir, "c.yaml")
	if err := os.WriteFile(file, []byte("storage:\n  path: \"data/from-yaml.db\"\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	cfg, err := Load(file)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Storage.Path != "data/from-yaml.db" {
		t.Errorf("yaml path = %q", cfg.Storage.Path)
	}

	t.Setenv("UZEK_DB_PATH", " /var/lib/uzek/uzek.db ")
	if cfg, err = Load(file); err != nil || cfg.Storage.Path != "/var/lib/uzek/uzek.db" {
		t.Errorf("UZEK_DB_PATH must win over yaml: %q %v", cfg.Storage.Path, err)
	}

	// No path anywhere: memory only, as before ADR-005.
	t.Setenv("UZEK_DB_PATH", "")
	if cfg, err = Load(filepath.Join(dir, "missing.yaml")); err != nil || cfg.Storage.Path != "" {
		t.Errorf("default storage path = %q %v, want empty", cfg.Storage.Path, err)
	}
}

func TestDesktopFromEnv(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "none.yaml")
	cfg, err := Load(missing)
	if err != nil || cfg.Desktop != (DesktopConfig{}) {
		t.Fatalf("the private mode must be off by default: %+v, %v", cfg, err)
	}
	t.Setenv("UZEK_GUACD_ADDR", "guacd:4822")
	t.Setenv("UZEK_DESKTOP_SECURITY", "tls")
	t.Setenv("UZEK_DESKTOP_KEYBOARD", "en-us-qwerty")
	cfg, err = Load(missing)
	want := DesktopConfig{GuacdAddr: "guacd:4822", Security: "tls", KeyboardLayout: "en-us-qwerty"}
	if err != nil || cfg.Desktop != want {
		t.Fatalf("got %+v, %v", cfg, err)
	}
	t.Setenv("UZEK_DESKTOP_SECURITY", "none")
	if _, err := Load(missing); err == nil {
		t.Error("an unknown security mode was accepted")
	}
	t.Setenv("UZEK_DESKTOP_SECURITY", "")
	t.Setenv("UZEK_GUACD_ADDR", "guacd")
	if _, err := Load(missing); err == nil {
		t.Error("an address without a port was accepted")
	}
}

func TestMeetingsEnv(t *testing.T) {
	t.Setenv("UZEK_LIVEKIT_URL", "http://livekit:7880")
	t.Setenv("UZEK_LIVEKIT_SECRET", "")
	path := filepath.Join(t.TempDir(), "config.yaml")
	if err := os.WriteFile(path, []byte("server:\n  port: 8080\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	cfg, err := Load(path)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Meetings.Enabled() {
		t.Error("meetings are on without a secret")
	}
	t.Setenv("UZEK_LIVEKIT_SECRET", strings.Repeat("s", 32))
	t.Setenv("UZEK_PUBLIC_PANEL_URL", "https://panel.example")
	if cfg, err = Load(path); err != nil || !cfg.Meetings.Enabled() || cfg.Meetings.Key != "uzek" {
		t.Errorf("%+v, %v", cfg.Meetings, err)
	}
	t.Setenv("UZEK_PUBLIC_PANEL_URL", "http://panel.example")
	if _, err = Load(path); err == nil {
		t.Error("an http address was accepted for the secure one")
	}
}

func TestChatLimits(t *testing.T) {
	load := func() (*Config, error) { c := &Config{}; return c, c.applyEnv() }
	c, err := load()
	if err != nil || c.Chat != (ChatConfig{MaxFileMB: 1024, MaxTotalMB: 20480}) {
		t.Fatalf("%+v, %v", c.Chat, err)
	}
	t.Setenv("UZEK_CHAT_MAX_FILE_MB", "50")
	if c, err = load(); err != nil || c.Chat.MaxFileMB != 50 {
		t.Fatalf("%+v, %v", c.Chat, err)
	}
	t.Setenv("UZEK_CHAT_MAX_TOTAL_MB", "10 GB")
	if _, err = load(); err == nil {
		t.Fatal("10 GB is taken for a number of megabytes")
	}
}

func TestMemberLimits(t *testing.T) {
	load := func() (*Config, error) { c := &Config{}; return c, c.applyEnv() }
	c, err := load()
	if err != nil || c.Members != (MembersConfig{MaxComputers: 10, MaxAccounts: 10, MaxStorageMB: 1024}) {
		t.Fatalf("%+v, %v", c.Members, err)
	}
	t.Setenv("UZEK_MEMBER_MAX_COMPUTERS", "3")
	t.Setenv("UZEK_MEMBER_MAX_STORAGE_MB", "50")
	if c, err = load(); err != nil || c.Members != (MembersConfig{MaxComputers: 3, MaxAccounts: 10, MaxStorageMB: 50}) {
		t.Fatalf("%+v, %v", c.Members, err)
	}
	t.Setenv("UZEK_MEMBER_MAX_ACCOUNTS", "0")
	if _, err = load(); err == nil {
		t.Fatal("no accounts at all")
	}
}

// Sign-up stays closed until the server's owner opens it (ADR-017).
func TestSignUpEnv(t *testing.T) {
	for _, name := range []string{"UZEK_SIGNUP", "UZEK_SMTP_ADDR", "UZEK_SMTP_USER", "UZEK_SMTP_PASSWORD", "UZEK_SMTP_FROM", "UZEK_NOTICE_FILE"} {
		t.Setenv(name, "")
	}
	cfg, err := Load(filepath.Join(t.TempDir(), "missing.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Auth.SignUp || cfg.Mail != (MailConfig{}) {
		t.Errorf("default: sign-up %v, mail %+v", cfg.Auth.SignUp, cfg.Mail)
	}

	t.Setenv("UZEK_SIGNUP", "true")
	t.Setenv("UZEK_SMTP_ADDR", "smtp.example.com:587")
	t.Setenv("UZEK_SMTP_USER", "u")
	t.Setenv("UZEK_SMTP_PASSWORD", "p")
	t.Setenv("UZEK_SMTP_FROM", "no-reply@example.com")
	t.Setenv("UZEK_NOTICE_FILE", "/app/metinler/aydinlatma.md")
	cfg, err = Load(filepath.Join(t.TempDir(), "missing.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	want := MailConfig{Addr: "smtp.example.com:587", User: "u", Password: "p", From: "no-reply@example.com"}
	if !cfg.Auth.SignUp || cfg.Mail != want || cfg.Auth.NoticeFile != "/app/metinler/aydinlatma.md" {
		t.Errorf("from env: %+v, mail %+v", cfg.Auth, cfg.Mail)
	}
}

func TestICEEnv(t *testing.T) {
	const secret = "0123456789abcdef0123456789abcdef"
	for _, tc := range []struct {
		name               string
		stun, turn, secret string
		wantSTUN, wantTURN []string
		wantErr            bool
	}{
		{name: "nothing set: Google's STUN, no relay", wantSTUN: []string{"stun:stun.l.google.com:19302", "stun:stun1.l.google.com:19302"}},
		{
			name: "own server", stun: "stun:a.example:3478", secret: secret,
			turn:     "turn:a.example:3478?transport=udp, turn:a.example:3478?transport=tcp",
			wantSTUN: []string{"stun:a.example:3478"},
			wantTURN: []string{"turn:a.example:3478?transport=udp", "turn:a.example:3478?transport=tcp"},
		},
		{name: "relay without a secret", turn: "turn:a.example:3478", wantErr: true},
		{name: "address without turn:", turn: "a.example:3478", secret: secret, wantErr: true},
		{name: "a comma at the end", turn: "turn:a.example:3478,", secret: secret, wantErr: true},
		{name: "TURN address as STUN", stun: "turn:a.example:3478", wantErr: true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Setenv("UZEK_STUN_URLS", tc.stun)
			t.Setenv("UZEK_TURN_URLS", tc.turn)
			t.Setenv("UZEK_TURN_SECRET", tc.secret)
			cfg, err := Load(filepath.Join(t.TempDir(), "missing.yaml"))
			if (err != nil) != tc.wantErr {
				t.Fatalf("error %v, want one: %v", err, tc.wantErr)
			}
			if err != nil {
				return
			}
			if !slices.Equal(cfg.ICE.STUNURLs, tc.wantSTUN) || !slices.Equal(cfg.ICE.TURNURLs, tc.wantTURN) {
				t.Errorf("got %+v", cfg.ICE)
			}
		})
	}
}
