package config

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestEnrollmentMode(t *testing.T) {
	cases := []struct {
		auth AuthConfig
		want string
	}{
		{AuthConfig{}, EnrollmentClosed},
		{AuthConfig{AllowOpenEnrollment: true}, EnrollmentOpen},
		{AuthConfig{EnrollmentKey: "0123456789abcdef"}, EnrollmentKeyRequired},
		// A key always wins over the development flag.
		{AuthConfig{EnrollmentKey: "0123456789abcdef", AllowOpenEnrollment: true}, EnrollmentKeyRequired},
	}
	for _, tc := range cases {
		if got := tc.auth.EnrollmentMode(); got != tc.want {
			t.Errorf("%+v: mode %q, want %q", tc.auth, got, tc.want)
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
	if got := cfg.Auth.EnrollmentMode(); got != EnrollmentClosed {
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
	if !cfg.Auth.AllowOpenEnrollment || cfg.Auth.EnrollmentMode() != EnrollmentOpen {
		t.Fatalf("config file flag not read: %+v", cfg.Auth)
	}

	// The environment turns the file's flag off again.
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "false")
	if cfg, _ = Load(path); cfg.Auth.EnrollmentMode() != EnrollmentClosed {
		t.Fatalf("UZEK_ALLOW_OPEN_ENROLLMENT=false: mode %q", cfg.Auth.EnrollmentMode())
	}

	// A key from the environment (with a stray newline from a .env file)
	// requires it, open flag or not.
	t.Setenv("UZEK_ALLOW_OPEN_ENROLLMENT", "true")
	t.Setenv("UZEK_ENROLLMENT_KEY", "0123456789abcdef0123\n")
	cfg, _ = Load(path)
	if cfg.Auth.EnrollmentKey != "0123456789abcdef0123" {
		t.Fatalf("key %q not trimmed", cfg.Auth.EnrollmentKey)
	}
	if cfg.Auth.EnrollmentMode() != EnrollmentKeyRequired {
		t.Fatalf("mode %q, want key", cfg.Auth.EnrollmentMode())
	}
	if err := cfg.Auth.CheckEnrollmentKey(); err != nil {
		t.Fatal(err)
	}
}
