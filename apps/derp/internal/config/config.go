package config

import (
	"os"

	"gopkg.in/yaml.v3"
)

type Config struct {
	Server ServerConfig `yaml:"server"`
	TLS    TLSConfig    `yaml:"tls"`
	Region RegionConfig `yaml:"region"`
	STUN   string       `yaml:"stun"`
	// PrivateKey is the server's base64 X25519 key. Empty: PrivateKeyFile
	// is used, or a new key is generated at every start.
	PrivateKey string `yaml:"private_key"`
	// PrivateKeyFile is read at start; when it does not exist a new key is
	// generated and written there.
	PrivateKeyFile string `yaml:"private_key_file"`
	// VerifyClients relays only for nodes the control plane knows
	// (ControlURL + VerifyKey). A VerifyKey turns it on by itself.
	VerifyClients bool `yaml:"verify_clients"`
	// ControlURL is the control plane's base URL for verification.
	ControlURL string `yaml:"control_url"`
	// VerifyKey is shared with the control plane (mesh.derp_verify_key).
	// Overridden by UZEK_DERP_VERIFY_KEY.
	VerifyKey string        `yaml:"verify_key"`
	Metrics   MetricsConfig `yaml:"metrics"`
}

type ServerConfig struct {
	HTTPAddr string `yaml:"http_addr"`
}

type TLSConfig struct {
	// Mode is "manual" (cert_file/key_file) or "off" (plain HTTP, for local
	// tests or behind a TLS-terminating reverse proxy).
	Mode             string `yaml:"mode"`
	CertFile         string `yaml:"cert_file"`
	KeyFile          string `yaml:"key_file"`
	CertDir          string `yaml:"cert_dir"`
	LetsEncryptCache string `yaml:"letsencrypt_cache"`
}

type RegionConfig struct {
	ID   int    `yaml:"id"`
	Code string `yaml:"code"`
	Name string `yaml:"name"`
}

type MetricsConfig struct {
	Enabled bool `yaml:"enabled"`
	Port    int  `yaml:"port"`
}

func Load(path string) (*Config, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			cfg := Default()
			cfg.applyEnv()
			return cfg, nil
		}
		return nil, err
	}

	var cfg Config
	if err := yaml.Unmarshal(data, &cfg); err != nil {
		return nil, err
	}

	cfg.applyDefaults()
	cfg.applyEnv()
	return &cfg, nil
}

// applyEnv reads secrets from the environment.
func (c *Config) applyEnv() {
	if v := os.Getenv("UZEK_DERP_VERIFY_KEY"); v != "" {
		c.VerifyKey = v
	}
	if v := os.Getenv("UZEK_CONTROL_URL"); v != "" {
		c.ControlURL = v
	}
	if c.VerifyKey != "" {
		c.VerifyClients = true
	}
}

func Default() *Config {
	return &Config{
		Server: ServerConfig{
			HTTPAddr: ":8081",
		},
		TLS: TLSConfig{
			Mode:    "manual",
			CertDir: "/app/certs",
		},
		Region: RegionConfig{
			ID:   1,
			Code: "fra",
			Name: "Frankfurt",
		},
		STUN: ":3478",
		Metrics: MetricsConfig{
			Enabled: true,
			Port:    9091,
		},
	}
}

func (c *Config) applyDefaults() {
	if c.Server.HTTPAddr == "" {
		c.Server.HTTPAddr = ":8081"
	}
	if c.TLS.Mode == "" {
		c.TLS.Mode = "manual"
	}
	if c.Region.ID == 0 {
		c.Region.ID = 1
	}
	if c.Region.Code == "" {
		c.Region.Code = "fra"
	}
	if c.STUN == "" {
		c.STUN = ":3478"
	}
	if c.Metrics.Port == 0 {
		c.Metrics.Port = 9091
	}
}
