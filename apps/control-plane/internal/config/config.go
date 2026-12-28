package config

import (
	"errors"
	"fmt"
	"net"
	"net/url"
	"os"
	"strconv"
	"strings"
	"time"

	"gopkg.in/yaml.v3"
)

type Config struct {
	Server    ServerConfig    `yaml:"server"`
	Auth      AuthConfig      `yaml:"auth"`
	Mail      MailConfig      `yaml:"mail"`
	DERP      DERPConfig      `yaml:"derp"`
	Policy    PolicyConfig    `yaml:"policy"`
	Mesh      MeshConfig      `yaml:"mesh"`
	Storage   StorageConfig   `yaml:"storage"`
	Desktop   DesktopConfig   `yaml:"desktop"`
	Meetings  MeetingsConfig  `yaml:"meetings"`
	Chat      ChatConfig      `yaml:"chat"`
	ICE       ICEConfig       `yaml:"ice"`
	Members   MembersConfig   `yaml:"members"`
	Telemetry TelemetryConfig `yaml:"telemetry"`
}

// StorageConfig says where the control plane keeps its state (ADR-005).
type StorageConfig struct {
	// Path is the SQLite file: the node registry (identities, public keys,
	// tags), one-time enrollment keys and the policy saved from the panel.
	// Overridden by UZEK_DB_PATH. Empty keeps everything in memory, as before
	// (lost on a restart), and turns one-time keys off.
	Path string `yaml:"path"`
}

// DesktopConfig configures the panel's private mode, which connects through
// Windows Remote Desktop (ADR-007).
type DesktopConfig struct {
	// GuacdAddr is the host:port of guacd, the Apache Guacamole proxy that
	// speaks RDP. Overridden by UZEK_GUACD_ADDR. Empty turns the mode off.
	// guacd has no authentication: only the control plane may reach it.
	GuacdAddr string `yaml:"guacd_addr"`
	// Security is how guacd signs in to Windows: nla (default), tls, rdp or
	// any. Overridden by UZEK_DESKTOP_SECURITY.
	Security string `yaml:"security"`
	// KeyboardLayout is the keyboard Windows is told the user has, as guacd
	// names it: tr-tr-qwerty (default), en-us-qwerty, ... Overridden by
	// UZEK_DESKTOP_KEYBOARD.
	KeyboardLayout string `yaml:"keyboard_layout"`
}

// MeetingsConfig configures meetings (ADR-010). They need storage.path too.
type MeetingsConfig struct {
	// LiveKitURL is where the control plane reaches LiveKit, the media server
	// (http://livekit:7880). Overridden by UZEK_LIVEKIT_URL. Meetings are off
	// while this or Secret is empty.
	LiveKitURL string `yaml:"livekit_url"`
	// Key and Secret are the pair LiveKit is started with. Overridden by
	// UZEK_LIVEKIT_KEY (default "uzek") and UZEK_LIVEKIT_SECRET.
	Key    string `yaml:"key"`
	Secret string `yaml:"secret"`
	// SecureURL is the panel's https address, shown to people who opened the
	// panel over http: browsers give a page a camera and a microphone only
	// over https. Overridden by UZEK_PUBLIC_PANEL_URL. Optional.
	SecureURL string `yaml:"secure_url"`
}

// Enabled reports whether a media server is configured.
func (m MeetingsConfig) Enabled() bool { return m.LiveKitURL != "" && m.Secret != "" }

func (m MeetingsConfig) check() error {
	if m.SecureURL == "" {
		return nil
	}
	if u, err := url.Parse(m.SecureURL); err != nil || u.Scheme != "https" || u.Host == "" {
		return fmt.Errorf("meetings.secure_url / UZEK_PUBLIC_PANEL_URL: %q is not an https address", m.SecureURL)
	}
	return nil
}

// MailConfig is the SMTP server mail goes out through (ADR-017): the code that
// shows somebody signing up owns the email. Overridden by UZEK_SMTP_ADDR,
// UZEK_SMTP_USER, UZEK_SMTP_PASSWORD and UZEK_SMTP_FROM.
type MailConfig struct {
	// Addr is host:port. Empty: no mail is sent, and the emails of those who
	// sign up are not checked.
	Addr     string `yaml:"smtp_addr"`
	User     string `yaml:"smtp_user"`
	Password string `yaml:"smtp_password"`
	// From is the sender, User when empty.
	From string `yaml:"from"`
}

// ChatConfig configures the panel's conversations (ADR-011). They are on
// whenever storage.path is set.
type ChatConfig struct {
	// MaxFileMB is the largest file people can send each other, MaxTotalMB what
	// all files may take on the disk. Overridden by UZEK_CHAT_MAX_FILE_MB
	// (default 1024) and UZEK_CHAT_MAX_TOTAL_MB (default 20480).
	MaxFileMB  int64 `yaml:"max_file_mb"`
	MaxTotalMB int64 `yaml:"max_total_mb"`
}

// ICEConfig names the servers that help a panel and a computer find a way to
// each other (ADR-019). The panel gets them from internal/ice.
type ICEConfig struct {
	// STUNURLs tell a browser its public address. Overridden by UZEK_STUN_URLS
	// (comma separated). Default: Google's.
	STUNURLs []string `yaml:"stun_urls"`
	// TURNURLs are the addresses of a coturn that passes the picture on when no
	// direct way opens, for example "turn:panel.example.com:3478?transport=udp".
	// Overridden by UZEK_TURN_URLS (comma separated). Empty: no relay.
	TURNURLs []string `yaml:"turn_urls"`
	// TURNSecret is coturn's static-auth-secret. Overridden by UZEK_TURN_SECRET.
	TURNSecret string `yaml:"turn_secret"`
}

func (c ICEConfig) check() error {
	for _, list := range []struct {
		setting, scheme string
		urls            []string
	}{
		{"ice.stun_urls / UZEK_STUN_URLS", "stun", c.STUNURLs},
		{"ice.turn_urls / UZEK_TURN_URLS", "turn", c.TURNURLs},
	} {
		for _, u := range list.urls {
			// A browser refuses the whole list for one bad address.
			scheme, host, _ := strings.Cut(u, ":")
			if strings.TrimSuffix(scheme, "s") != list.scheme || host == "" {
				return fmt.Errorf("%s: %q is not a %s: address", list.setting, u, list.scheme)
			}
		}
	}
	if len(c.TURNURLs) > 0 && len(c.TURNSecret) < 32 {
		return errors.New("ice.turn_secret / UZEK_TURN_SECRET must be at least 32 characters (openssl rand -hex 32)")
	}
	return nil
}

// MembersConfig is how much each of those who sign up on their own may have
// (ADR-017). The companies of the server's own admin have no limits.
type MembersConfig struct {
	// Overridden by UZEK_MEMBER_MAX_COMPUTERS (default 10),
	// UZEK_MEMBER_MAX_ACCOUNTS (default 10) and UZEK_MEMBER_MAX_STORAGE_MB
	// (default 1024): files in the chat and recordings of meetings together.
	MaxComputers int64 `yaml:"max_computers"`
	MaxAccounts  int64 `yaml:"max_accounts"`
	MaxStorageMB int64 `yaml:"max_storage_mb"`
}

type ServerConfig struct {
	GRPCAddr string    `yaml:"grpc_addr"`
	HTTPAddr string    `yaml:"http_addr"`
	TLS      TLSConfig `yaml:"tls"`
}

type TLSConfig struct {
	CertFile string `yaml:"cert_file"`
	KeyFile  string `yaml:"key_file"`
	Auto     bool   `yaml:"auto"` // Use Let's Encrypt
}

type AuthConfig struct {
	// JWTSecret signs tokens. Overridden by UZEK_JWT_SECRET. Must be at least
	// 32 bytes; otherwise a random per-process secret is used.
	JWTSecret     string        `yaml:"jwt_secret"`
	TokenExpiry   time.Duration `yaml:"token_expiry"`
	RefreshExpiry time.Duration `yaml:"refresh_expiry"`
	Issuer        string        `yaml:"issuer"`
	// EnrollmentKey is the shared key new agents may send to /api/v1/register
	// (X-Enrollment-Key header). Overridden by UZEK_ENROLLMENT_KEY. At least
	// MinEnrollmentKeyLength characters. Empty: only one-time keys from the
	// panel work, and without storage.path registration is closed, unless
	// AllowOpenEnrollment.
	EnrollmentKey string `yaml:"enrollment_key"`
	// AllowOpenEnrollment accepts registrations without a key while
	// EnrollmentKey is empty. Development only: anyone who reaches
	// /api/v1/register can then enroll a node. Ignored when a key is set.
	// Overridden by UZEK_ALLOW_OPEN_ENROLLMENT=true|false.
	AllowOpenEnrollment bool `yaml:"allow_open_enrollment"`
	// RequireNodeSignature refuses /api/v1/register requests that are not
	// signed with the node's private key. Overridden by
	// UZEK_REQUIRE_NODE_SIGNATURE=true|false.
	RequireNodeSignature bool `yaml:"require_node_signature"`
	// SignUp lets anybody who reaches the panel make an account of their own
	// (ADR-017). Needs storage.path. Overridden by UZEK_SIGNUP=true|false.
	SignUp bool `yaml:"signup"`
	// NoticeFile is the text about personal data people can read before they
	// sign up. Overridden by UZEK_NOTICE_FILE. Optional.
	NoticeFile string `yaml:"notice_file"`
	// Users who can sign in to the panel. Generate a hash with
	// `control-plane -hash-password`.
	Users []UserConfig `yaml:"users"`
}

// MinEnrollmentKeyLength is the shortest enrollment key the control plane
// accepts (openssl rand -hex 24 gives 48 characters).
const MinEnrollmentKeyLength = 16

// Enrollment modes, see Config.EnrollmentMode.
const (
	EnrollmentKeyRequired = "key"
	EnrollmentOneTime     = "one_time"
	EnrollmentOpen        = "open"
	EnrollmentClosed      = "closed"
)

// EnrollmentMode says how a new node gets in through /api/v1/register: "key"
// (the shared enrollment key or, with storage, a one-time key from the
// panel), "one_time" (no shared key: only one-time keys), "open" (no key,
// development mode) or "closed" (no shared key and no storage for one-time
// keys: every registration is refused).
func (c *Config) EnrollmentMode() string {
	switch {
	case c.Auth.EnrollmentKey != "":
		return EnrollmentKeyRequired
	case c.Auth.AllowOpenEnrollment:
		return EnrollmentOpen
	case c.Storage.Path != "":
		return EnrollmentOneTime
	default:
		return EnrollmentClosed
	}
}

// CheckEnrollmentKey reports a configured enrollment key that is too short
// or has surrounding spaces (a copy and paste mistake that agents would not
// repeat).
func (a AuthConfig) CheckEnrollmentKey() error {
	k := a.EnrollmentKey
	if k == "" {
		return nil
	}
	if strings.TrimSpace(k) != k {
		return fmt.Errorf("auth.enrollment_key / UZEK_ENROLLMENT_KEY starts or ends with whitespace")
	}
	if len(k) < MinEnrollmentKeyLength {
		return fmt.Errorf("auth.enrollment_key / UZEK_ENROLLMENT_KEY must be at least %d characters (openssl rand -hex 24)", MinEnrollmentKeyLength)
	}
	return nil
}

type UserConfig struct {
	Email        string `yaml:"email"`
	Name         string `yaml:"name"`
	Role         string `yaml:"role"`
	PasswordHash string `yaml:"password_hash"`
}

type DERPConfig struct {
	Regions       []DERPRegion `yaml:"regions"`
	DefaultRegion string       `yaml:"default_region"`
	STUNServers   []string     `yaml:"stun_servers"`
}

type DERPRegion struct {
	RegionID   int        `yaml:"region_id"`
	RegionCode string     `yaml:"region_code"`
	RegionName string     `yaml:"region_name"`
	Nodes      []DERPNode `yaml:"nodes"`
}

type DERPNode struct {
	Name     string `yaml:"name"`
	HostName string `yaml:"hostname"`
	IPv4     string `yaml:"ipv4"`
	IPv6     string `yaml:"ipv6"`
	Insecure bool   `yaml:"insecure"` // For self-signed certs in dev
	// URL is the relay's WebSocket URL (wss://host:port/derp). Empty:
	// wss://<hostname>/derp.
	URL string `yaml:"url"`
	// STUN is the relay's STUN address (host:port). Empty: <hostname>:3478.
	STUN string `yaml:"stun"`
	// PublicKey pins the relay's key (its /healthz shows it). Optional.
	PublicKey string `yaml:"public_key"`
}

// MeshConfig configures the mesh VPN API used by meshd.
type MeshConfig struct {
	// IPv4Prefix and IPv6Prefix are the mesh address ranges.
	IPv4Prefix string `yaml:"ipv4_prefix"`
	IPv6Prefix string `yaml:"ipv6_prefix"`
	// NodeKeyExpiry is how long a node's WireGuard key is valid; meshd
	// rotates it before then.
	NodeKeyExpiry time.Duration `yaml:"node_key_expiry"`
	// PollTimeout is how long a long poll waits for changes (keep it
	// below the HTTP write timeout of 30 s).
	PollTimeout time.Duration `yaml:"poll_timeout"`
	// DERPVerifyKey lets DERP servers ask which node keys may use them.
	// Overridden by UZEK_DERP_VERIFY_KEY. Empty disables the check.
	DERPVerifyKey string `yaml:"derp_verify_key"`
	// StateFile keeps mesh addresses and node keys across restarts
	// (without it a restart lets nodes claim each other's old addresses).
	StateFile string `yaml:"state_file"`
	// AllowOpenEnrollment runs the mesh even when enrollment is open
	// (auth.allow_open_enrollment) or closed. Then anyone who reaches the control plane can enroll a node and join
	// the mesh, so it is off by default.
	AllowOpenEnrollment bool `yaml:"allow_open_enrollment"`
	// AutoApprove lets every enrolled node into the mesh at once. Off (the
	// default), a panel user approves each new node first (Mesh Ağı page,
	// POST /api/v1/mesh/nodes/:id/approve). Overridden by
	// UZEK_MESH_AUTO_APPROVE=true|false.
	AutoApprove bool `yaml:"auto_approve"`
}

type PolicyConfig struct {
	DefaultACL    []ACLRule         `yaml:"default_acl"`
	TagOwners     map[string]string `yaml:"tag_owners"`
	SubnetRouters []string          `yaml:"subnet_routers"`
	ExitNodes     []string          `yaml:"exit_nodes"`
}

type ACLRule struct {
	Action   string   `yaml:"action"`   // accept, deny
	Src      []string `yaml:"src"`      // tags, CIDRs
	Dst      []string `yaml:"dst"`      // tags, CIDRs
	Ports    []string `yaml:"ports"`    // port ranges
	Protocol string   `yaml:"protocol"` // tcp, udp, icmp
}

type TelemetryConfig struct {
	Enabled      bool    `yaml:"enabled"`
	ServiceName  string  `yaml:"service_name"`
	OTLPEndpoint string  `yaml:"otlp_endpoint"`
	MetricsPort  int     `yaml:"metrics_port"`
	SamplingRate float64 `yaml:"sampling_rate"`
}

func Load(path string) (*Config, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		// Return default config if file doesn't exist
		if os.IsNotExist(err) {
			cfg := Default()
			if err := cfg.applyEnv(); err != nil {
				return nil, err
			}
			return cfg, nil
		}
		return nil, err
	}

	var cfg Config
	if err := yaml.Unmarshal(data, &cfg); err != nil {
		return nil, err
	}

	// Apply defaults for missing values
	cfg.applyDefaults()
	if err := cfg.applyEnv(); err != nil {
		return nil, err
	}
	return &cfg, nil
}

// applyEnv lets secrets come from the environment instead of the config file.
// It fails on a malformed value that would otherwise be ignored silently.
func (c *Config) applyEnv() error {
	if v := os.Getenv("UZEK_JWT_SECRET"); v != "" {
		c.Auth.JWTSecret = v
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_DB_PATH")); v != "" {
		c.Storage.Path = v
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_ENROLLMENT_KEY")); v != "" {
		c.Auth.EnrollmentKey = v
	}
	if v := os.Getenv("UZEK_REQUIRE_NODE_SIGNATURE"); v != "" {
		c.Auth.RequireNodeSignature = v == "1" || strings.EqualFold(v, "true")
	}
	if v := os.Getenv("UZEK_ALLOW_OPEN_ENROLLMENT"); v != "" {
		c.Auth.AllowOpenEnrollment = v == "1" || strings.EqualFold(v, "true")
	}
	if v := os.Getenv("UZEK_SIGNUP"); v != "" {
		c.Auth.SignUp = v == "1" || strings.EqualFold(v, "true")
	}
	for name, field := range map[string]*string{
		"UZEK_NOTICE_FILE":   &c.Auth.NoticeFile,
		"UZEK_SMTP_ADDR":     &c.Mail.Addr,
		"UZEK_SMTP_USER":     &c.Mail.User,
		"UZEK_SMTP_PASSWORD": &c.Mail.Password,
		"UZEK_SMTP_FROM":     &c.Mail.From,
	} {
		if v := strings.TrimSpace(os.Getenv(name)); v != "" {
			*field = v
		}
	}
	if v := os.Getenv("UZEK_DERP_VERIFY_KEY"); v != "" {
		c.Mesh.DERPVerifyKey = v
	}
	// UZEK_DERP_URL sets the address clients use for the default region's
	// first relay (for example wss://derp.example.com:8081/derp). Its STUN
	// address moves to the same host and keeps the port configured in
	// config.yaml (3478 when none is). UZEK_DERP_STUN (host:port) sets the
	// STUN address outright, for a STUN port published elsewhere.
	stunEnv := strings.TrimSpace(os.Getenv("UZEK_DERP_STUN"))
	if stunEnv != "" {
		if err := checkHostPort(stunEnv); err != nil {
			return fmt.Errorf("UZEK_DERP_STUN: %w", err)
		}
	}
	if n := c.defaultDERPNode(); n != nil {
		if v := os.Getenv("UZEK_DERP_URL"); v != "" {
			n.URL = v
			if u, err := url.Parse(v); err == nil && u.Hostname() != "" {
				port := "3478"
				if _, p, err := net.SplitHostPort(n.STUN); err == nil && p != "" {
					port = p
				}
				n.STUN = net.JoinHostPort(u.Hostname(), port)
			}
		}
		if stunEnv != "" {
			n.STUN = stunEnv
		}
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_GUACD_ADDR")); v != "" {
		c.Desktop.GuacdAddr = v
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_DESKTOP_SECURITY")); v != "" {
		c.Desktop.Security = v
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_DESKTOP_KEYBOARD")); v != "" {
		c.Desktop.KeyboardLayout = v
	}
	if err := c.Desktop.check(); err != nil {
		return err
	}
	for name, field := range map[string]*string{
		"UZEK_LIVEKIT_URL":      &c.Meetings.LiveKitURL,
		"UZEK_LIVEKIT_KEY":      &c.Meetings.Key,
		"UZEK_LIVEKIT_SECRET":   &c.Meetings.Secret,
		"UZEK_PUBLIC_PANEL_URL": &c.Meetings.SecureURL,
	} {
		if v := strings.TrimSpace(os.Getenv(name)); v != "" {
			*field = v
		}
	}
	if c.Meetings.Key == "" {
		c.Meetings.Key = "uzek"
	}
	if err := c.Meetings.check(); err != nil {
		return err
	}
	for _, limit := range []struct {
		env      string
		field    *int64
		standard int64
	}{
		{"UZEK_CHAT_MAX_FILE_MB", &c.Chat.MaxFileMB, 1024},
		{"UZEK_CHAT_MAX_TOTAL_MB", &c.Chat.MaxTotalMB, 20 * 1024},
		{"UZEK_MEMBER_MAX_COMPUTERS", &c.Members.MaxComputers, 10},
		{"UZEK_MEMBER_MAX_ACCOUNTS", &c.Members.MaxAccounts, 10},
		{"UZEK_MEMBER_MAX_STORAGE_MB", &c.Members.MaxStorageMB, 1024},
	} {
		if v := strings.TrimSpace(os.Getenv(limit.env)); v != "" {
			n, err := strconv.ParseInt(v, 10, 64)
			if err != nil || n <= 0 {
				return fmt.Errorf("%s: %q is not a whole number above 0", limit.env, v)
			}
			*limit.field = n
		}
		if *limit.field <= 0 {
			*limit.field = limit.standard
		}
	}
	for name, field := range map[string]*[]string{
		"UZEK_STUN_URLS": &c.ICE.STUNURLs,
		"UZEK_TURN_URLS": &c.ICE.TURNURLs,
	} {
		if v := strings.TrimSpace(os.Getenv(name)); v != "" {
			*field = nil
			for _, u := range strings.Split(v, ",") {
				*field = append(*field, strings.TrimSpace(u))
			}
		}
	}
	if v := strings.TrimSpace(os.Getenv("UZEK_TURN_SECRET")); v != "" {
		c.ICE.TURNSecret = v
	}
	if len(c.ICE.STUNURLs) == 0 {
		c.ICE.STUNURLs = []string{"stun:stun.l.google.com:19302", "stun:stun1.l.google.com:19302"}
	}
	if err := c.ICE.check(); err != nil {
		return err
	}
	if v := os.Getenv("UZEK_MESH_AUTO_APPROVE"); v != "" {
		c.Mesh.AutoApprove = v == "1" || strings.EqualFold(v, "true")
	}
	return nil
}

// defaultDERPNode is the default region's first relay, or nil.
func (c *Config) defaultDERPNode() *DERPNode {
	for i := range c.DERP.Regions {
		if c.DERP.Regions[i].RegionCode == c.DERP.DefaultRegion && len(c.DERP.Regions[i].Nodes) > 0 {
			return &c.DERP.Regions[i].Nodes[0]
		}
	}
	return nil
}

func (d DesktopConfig) check() error {
	if d.GuacdAddr != "" {
		if err := checkHostPort(d.GuacdAddr); err != nil {
			return fmt.Errorf("desktop.guacd_addr / UZEK_GUACD_ADDR: %w", err)
		}
	}
	switch d.Security {
	case "", "nla", "nla-ext", "tls", "rdp", "any":
		return nil
	}
	return fmt.Errorf("desktop.security / UZEK_DESKTOP_SECURITY: %q is not nla, nla-ext, tls, rdp or any", d.Security)
}

// checkHostPort accepts host:port with a non-empty host and a port in 1-65535.
func checkHostPort(s string) error {
	host, port, err := net.SplitHostPort(s)
	if err != nil {
		return fmt.Errorf("%q is not host:port: %w", s, err)
	}
	if host == "" {
		return fmt.Errorf("%q has no host", s)
	}
	if p, err := strconv.Atoi(port); err != nil || p < 1 || p > 65535 {
		return fmt.Errorf("%q has an invalid port", s)
	}
	return nil
}

func Default() *Config {
	cfg := &Config{
		Server: ServerConfig{
			GRPCAddr: ":50051",
			HTTPAddr: ":8080",
			TLS: TLSConfig{
				Auto: true,
			},
		},
		Auth: AuthConfig{
			JWTSecret:     "",
			TokenExpiry:   15 * time.Minute,
			RefreshExpiry: 7 * 24 * time.Hour,
			Issuer:        "uzak-ekran-control-plane",
		},
		DERP: DERPConfig{
			DefaultRegion: "fra",
			STUNServers:   []string{"stun.l.google.com:19302", "stun1.l.google.com:19302"},
			Regions: []DERPRegion{
				{
					RegionID:   1,
					RegionCode: "fra",
					RegionName: "Frankfurt",
					Nodes: []DERPNode{
						{Name: "fra-1", HostName: "derp-fra-1.uzak-ekran.local", IPv4: "10.0.1.1"},
					},
				},
				{
					RegionID:   2,
					RegionCode: "sin",
					RegionName: "Singapore",
					Nodes: []DERPNode{
						{Name: "sin-1", HostName: "derp-sin-1.uzak-ekran.local", IPv4: "10.0.2.1"},
					},
				},
			},
		},
		Policy: PolicyConfig{
			DefaultACL: []ACLRule{
				{Action: "accept", Src: []string{"*"}, Dst: []string{"*"}, Ports: []string{"*"}},
			},
		},
		Telemetry: TelemetryConfig{
			Enabled:      true,
			ServiceName:  "uzak-ekran-control-plane",
			OTLPEndpoint: "http://localhost:4317",
			MetricsPort:  9090,
			SamplingRate: 1.0,
		},
	}
	return cfg
}

func (c *Config) applyDefaults() {
	if c.Server.GRPCAddr == "" {
		c.Server.GRPCAddr = ":50051"
	}
	if c.Server.HTTPAddr == "" {
		c.Server.HTTPAddr = ":8080"
	}
	if c.Auth.TokenExpiry == 0 {
		c.Auth.TokenExpiry = 15 * time.Minute
	}
	if c.Auth.Issuer == "" {
		c.Auth.Issuer = "uzak-ekran-control-plane"
	}
	if c.Auth.RefreshExpiry == 0 {
		c.Auth.RefreshExpiry = 7 * 24 * time.Hour
	}
	if c.DERP.DefaultRegion == "" {
		c.DERP.DefaultRegion = "fra"
	}
	if len(c.DERP.STUNServers) == 0 {
		c.DERP.STUNServers = []string{"stun.l.google.com:19302"}
	}
	if c.Telemetry.ServiceName == "" {
		c.Telemetry.ServiceName = "uzak-ekran-control-plane"
	}
	if c.Telemetry.MetricsPort == 0 {
		c.Telemetry.MetricsPort = 9090
	}
}
