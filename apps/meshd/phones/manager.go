// Package phones lets phones and tablets into the mesh with the official
// WireGuard app (ADR-012).
//
// The app speaks plain WireGuard: it knows neither the control plane nor
// DERP nor path discovery. The meshd that runs this package stands in for
// it. For every phone it runs a complete mesh node of its own (identity,
// address, packet filter, paths), which the control plane and the other
// nodes treat like any computer: a panel user approves it, the ACL applies
// to it, deleting it in the panel cuts it off everywhere. The phone's
// packets reach that node through one WireGuard device shared by all phones
// (gateway), which listens on a fixed UDP port.
package phones

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode"

	"uzek.local/derp/key"
	"uzek.local/meshd/control"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/internal/config"
)

// DefaultPort is the UDP port phones connect to.
const DefaultPort = 51820

// addTimeout bounds how long Add waits for the phone's mesh address.
const addTimeout = 20 * time.Second

// Errors the caller can act on.
var (
	ErrNotFound = errors.New("phones: no such phone")
	ErrInvalid  = errors.New("phones: invalid request")
	// ErrNotForgotten: the phone's file could not be deleted.
	ErrNotForgotten = errors.New("phones: disconnected, but its file could not be deleted")
)

// Options configures a Manager.
type Options struct {
	// Dir keeps the phones' keys and identities.
	Dir        string
	ControlURL string
	// Port is the UDP port phones connect to (0: DefaultPort).
	Port uint16
	// Node is the template for each phone's mesh node: version, DERP and
	// STUN overrides, engine settings. The rest is filled in here.
	Node control.Options
	Logf func(format string, args ...any)
}

// Manager runs the phones of this gateway.
type Manager struct {
	opts Options
	logf func(string, ...any)

	// change serializes Run's start and stop, Add and Remove.
	change sync.Mutex
	ctx    context.Context // Run's; nil while not running

	mu     sync.Mutex
	set    settings
	gw     *gateway
	phones map[string]*phone
}

// settings is Dir/settings.json.
type settings struct {
	// Endpoint is the host:port phones reach this gateway at.
	Endpoint string `json:"endpoint"`
}

// record is a phone's Dir/<id>/phone.json.
type record struct {
	Name      string         `json:"name"`
	PublicKey string         `json:"public_key"`
	Addresses []netip.Prefix `json:"addresses"`
	Created   time.Time      `json:"created"`
}

type phone struct {
	id   string
	rec  record
	pub  key.Public
	link *link // in the gateway; nil while not added
	node *control.Node

	stop context.CancelFunc
	done chan struct{}
}

func (p *phone) addrs() []netip.Addr {
	out := make([]netip.Addr, 0, len(p.rec.Addresses))
	for _, a := range p.rec.Addresses {
		out = append(out, a.Addr())
	}
	return out
}

// New loads the phones in o.Dir; Run starts them.
func New(o Options) (*Manager, error) {
	logf := o.Logf
	if logf == nil {
		logf = func(string, ...any) {}
	}
	if o.Port == 0 {
		o.Port = DefaultPort
	}
	m := &Manager{opts: o, logf: logf, phones: make(map[string]*phone)}
	if b, err := os.ReadFile(filepath.Join(o.Dir, "settings.json")); err == nil {
		if err := json.Unmarshal(b, &m.set); err != nil {
			// Phones do not need it to connect; the next Add asks again.
			logf("phones: ignoring settings.json: %v", err)
			m.set = settings{}
		}
	} else if !errors.Is(err, os.ErrNotExist) {
		return nil, err
	}
	entries, err := os.ReadDir(o.Dir)
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		return nil, err
	}
	for _, e := range entries {
		if !e.IsDir() {
			continue
		}
		b, err := os.ReadFile(filepath.Join(o.Dir, e.Name(), "phone.json"))
		if errors.Is(err, os.ErrNotExist) {
			continue // an Add that did not finish
		}
		p := &phone{id: e.Name()}
		if err == nil {
			err = json.Unmarshal(b, &p.rec)
		}
		if err == nil {
			p.pub, err = key.ParsePublic(p.rec.PublicKey)
		}
		if err == nil && len(p.rec.Addresses) == 0 {
			err = errors.New("no addresses")
		}
		if err != nil {
			logf("phones: skipping %s: %v", e.Name(), err)
			continue
		}
		m.phones[p.id] = p
	}
	return m, nil
}

// Run keeps the phones connected until ctx ends.
func (m *Manager) Run(ctx context.Context) {
	m.change.Lock()
	m.ctx = ctx
	for _, p := range m.sorted() {
		if err := m.start(p); err != nil {
			m.logf("phones: %s: %v", p.rec.Name, err)
		}
	}
	m.change.Unlock()

	<-ctx.Done()

	m.change.Lock()
	defer m.change.Unlock()
	m.ctx = nil
	for _, p := range m.sorted() {
		m.halt(p)
	}
	m.closeGateway()
}

func (m *Manager) sorted() []*phone {
	m.mu.Lock()
	defer m.mu.Unlock()
	out := make([]*phone, 0, len(m.phones))
	for _, p := range m.phones {
		out = append(out, p)
	}
	slices.SortFunc(out, func(a, b *phone) int { return a.rec.Created.Compare(b.rec.Created) })
	return out
}

func (m *Manager) gateway() *gateway {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.gw
}

func (m *Manager) closeGateway() {
	m.mu.Lock()
	g := m.gw
	m.gw = nil
	m.mu.Unlock()
	if g != nil {
		g.close()
	}
}

// openGateway starts the WireGuard device for the phones if it is not
// running yet.
func (m *Manager) openGateway() (*gateway, error) {
	if g := m.gateway(); g != nil {
		return g, nil
	}
	priv, err := config.KeyFile(m.opts.Dir, "phone.key")
	if err != nil {
		return nil, err
	}
	port := m.opts.Port
	g, err := newGateway(priv, port, m.logf)
	if err != nil {
		return nil, err
	}
	m.logf("phones: WireGuard for phones on UDP port %d, key %s", port, priv.Public())
	m.mu.Lock()
	m.gw = g
	m.mu.Unlock()
	return g, nil
}

// newNode builds the mesh node of a phone that is in the gateway.
func (m *Manager) newNode(p *phone, enr *control.Enroller) (*control.Node, error) {
	keys := &config.Config{StateDir: filepath.Join(m.opts.Dir, p.id)}
	node, disco, err := keys.Keys()
	if err != nil {
		return nil, err
	}
	o := m.opts.Node
	o.Client = &control.Client{BaseURL: m.opts.ControlURL, Tokens: enr}
	o.NodeKey, o.DiscoKey = node, disco
	o.SaveNodeKey, o.SaveDiscoKey = keys.SaveNodeKey, keys.SaveDiscoKey
	o.StateDir = keys.StateDir
	o.Hostname, o.OS = p.rec.Name, "telefon"
	o.Engine.ListenPort = 0 // the fixed port belongs to this computer's node
	o.Logf = func(f string, a ...any) { m.logf("phone %s: %s", p.rec.Name, fmt.Sprintf(f, a...)) }
	o.Engine.Logf = o.Logf
	o.OnEngine = nil
	g, l := m.gateway(), p.link
	o.NewEngine = func(cfg engine.Config) (*engine.Engine, error) {
		if !slices.Equal(cfg.Addresses, p.rec.Addresses) {
			return nil, fmt.Errorf("its mesh address changed from %v to %v: remove the phone and add it again", p.rec.Addresses, cfg.Addresses)
		}
		cfg.MTU = engine.DefaultMTU
		return engine.New(cfg, g.meshTUN(l))
	}
	return control.New(o), nil
}

func (m *Manager) enroller(p *phone, enrollmentKey string) *control.Enroller {
	return &control.Enroller{
		BaseURL:       m.opts.ControlURL,
		HTTP:          &http.Client{Timeout: 30 * time.Second},
		StateDir:      filepath.Join(m.opts.Dir, p.id),
		EnrollmentKey: enrollmentKey,
		Hostname:      p.rec.Name,
	}
}

// start connects a known phone.
func (m *Manager) start(p *phone) error {
	g, err := m.openGateway()
	if err != nil {
		return err
	}
	if p.link, err = g.add(p.pub, p.addrs()); err != nil {
		return err
	}
	n, err := m.newNode(p, m.enroller(p, ""))
	if err != nil {
		return err
	}
	m.run(p, n)
	return nil
}

func (m *Manager) run(p *phone, n *control.Node) {
	ctx, cancel := context.WithCancel(m.ctx)
	done := make(chan struct{})
	m.mu.Lock()
	p.node, p.stop, p.done = n, cancel, done
	m.mu.Unlock()
	go func() {
		defer close(done)
		_ = n.Run(ctx)
	}()
}

func (m *Manager) halt(p *phone) {
	m.mu.Lock()
	stop, done := p.stop, p.done
	p.node, p.stop, p.done = nil, nil, nil
	m.mu.Unlock()
	if stop != nil {
		stop()
		<-done
	}
}

// AddRequest describes a new phone.
type AddRequest struct {
	Name string `json:"name"`
	// EnrollmentKey registers the phone with the control plane, like any
	// new computer (a one-time key from the panel).
	EnrollmentKey string `json:"enrollment_key"`
	// Endpoint is the host or host:port the phone reaches this gateway at
	// from the internet. Empty: the one used last.
	Endpoint string `json:"endpoint"`
}

// Added is a phone that was just added.
type Added struct {
	Phone
	Endpoint string `json:"gateway_endpoint"`
	// Config is the phone's WireGuard configuration. It holds the phone's
	// private key, which is not kept here: it cannot be shown again.
	Config string `json:"config"`
}

func checkName(name string) error {
	if name == "" || len(name) > 40 {
		return fmt.Errorf("%w: the name must have 1 to 40 characters", ErrInvalid)
	}
	for _, r := range name {
		if !unicode.IsPrint(r) {
			return fmt.Errorf("%w: the name has unprintable characters", ErrInvalid)
		}
	}
	return nil
}

// parseEndpoint returns ep as host and port (0: none given).
func parseEndpoint(ep string) (host string, port uint16, err error) {
	host = ep
	if h, p, err := net.SplitHostPort(ep); err == nil {
		n, err := strconv.ParseUint(p, 10, 16)
		if err != nil || n == 0 {
			return "", 0, fmt.Errorf("%w: bad port in %q", ErrInvalid, ep)
		}
		host, port = h, uint16(n)
	}
	if ip, err := netip.ParseAddr(host); err == nil {
		if ip.IsUnspecified() || ip.IsLoopback() || ip.Zone() != "" {
			return "", 0, fmt.Errorf("%w: phones cannot reach %s", ErrInvalid, ip)
		}
		return host, port, nil
	}
	if host == "" || len(host) > 253 || strings.Trim(host, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-.") != "" {
		return "", 0, fmt.Errorf("%w: %q is not a host name or address", ErrInvalid, ep)
	}
	return host, port, nil
}

// Add registers a phone as a new mesh node and returns its WireGuard
// configuration. The phone still waits for approval in the panel, unless
// the control plane approves every node.
func (m *Manager) Add(ctx context.Context, req AddRequest) (*Added, error) {
	req.Name = strings.TrimSpace(req.Name)
	if err := checkName(req.Name); err != nil {
		return nil, err
	}
	m.change.Lock()
	defer m.change.Unlock()
	if m.ctx == nil {
		return nil, errors.New("phones: not running")
	}
	set := m.settings()
	if req.Endpoint != "" {
		host, port, err := parseEndpoint(req.Endpoint)
		if err != nil {
			return nil, err
		}
		if port == 0 {
			port = m.opts.Port
		}
		set.Endpoint = net.JoinHostPort(host, strconv.Itoa(int(port)))
	}
	if set.Endpoint == "" {
		return nil, fmt.Errorf("%w: the address phones reach this computer at is needed", ErrInvalid)
	}
	for _, p := range m.sorted() {
		if strings.EqualFold(p.rec.Name, req.Name) {
			return nil, fmt.Errorf("%w: there is already a phone named %s", ErrInvalid, p.rec.Name)
		}
	}
	if err := m.saveSettings(set); err != nil {
		return nil, err
	}
	g, err := m.openGateway()
	if err != nil {
		return nil, err
	}

	var id [4]byte
	_, _ = rand.Read(id[:])
	priv := key.NewPrivate()
	p := &phone{id: hex.EncodeToString(id[:]), pub: priv.Public(), rec: record{Name: req.Name, PublicKey: priv.Public().String(), Created: time.Now().UTC()}}
	added := false
	defer func() {
		if !added {
			if err := m.drop(p); err != nil {
				m.logf("%v", err)
			}
		}
	}()

	ctx, cancel := context.WithTimeout(ctx, addTimeout)
	defer cancel()
	defer context.AfterFunc(m.ctx, cancel)()
	enr := m.enroller(p, req.EnrollmentKey)
	if _, err := enr.Token(ctx); err != nil {
		return nil, err
	}
	// The key has done its work: from here on the phone's machine key
	// identifies it.
	enr.EnrollmentKey = ""
	if p.rec.Addresses, err = m.firstLogin(ctx, p, enr); err != nil {
		return nil, err
	}
	if p.link, err = g.add(p.pub, p.addrs()); err != nil {
		return nil, err
	}
	b, err := json.MarshalIndent(p.rec, "", "  ")
	if err != nil {
		return nil, err
	}
	if err := writeFile(m.recordFile(p), append(b, '\n')); err != nil {
		return nil, err
	}
	n, err := m.newNode(p, enr)
	if err != nil {
		return nil, err
	}
	gwKey, err := config.KeyFile(m.opts.Dir, "phone.key")
	if err != nil {
		return nil, err
	}
	m.mu.Lock()
	m.phones[p.id] = p
	m.mu.Unlock()
	m.run(p, n)
	added = true
	m.logf("phones: added %s (%v)", p.rec.Name, p.rec.Addresses)
	return &Added{
		Phone:    Phone{ID: p.id, Name: p.rec.Name, Addresses: p.rec.Addresses, PendingApproval: true},
		Endpoint: set.Endpoint,
		Config:   wireguardConfig(p.rec, priv, gwKey.Public(), set.Endpoint),
	}, nil
}

// firstLogin gives the phone's node its mesh address: it is part of the
// configuration the phone gets.
func (m *Manager) firstLogin(ctx context.Context, p *phone, enr *control.Enroller) ([]netip.Prefix, error) {
	keys := &config.Config{StateDir: filepath.Join(m.opts.Dir, p.id)}
	node, disco, err := keys.Keys()
	if err != nil {
		return nil, err
	}
	c := &control.Client{BaseURL: m.opts.ControlURL, Tokens: enr}
	nm, err := c.Login(ctx, control.LoginRequest{
		NodeKey: node.Public().String(), DiscoKey: disco.Public().String(),
		Hostname: p.rec.Name, OS: "telefon", Version: m.opts.Node.Version,
	})
	if err != nil {
		return nil, err
	}
	if nm.Self == nil || len(nm.Self.Addresses) == 0 {
		return nil, errors.New("phones: the control plane gave no address")
	}
	var out []netip.Prefix
	for _, s := range nm.Self.Addresses {
		a, err := netip.ParsePrefix(s)
		if err != nil {
			return nil, err
		}
		out = append(out, a)
	}
	return out, nil
}

// recordFile is what makes a phone known at the next start.
func (m *Manager) recordFile(p *phone) string {
	return filepath.Join(m.opts.Dir, p.id, "phone.json")
}

// writeFile replaces path as a whole: after a crash or on a full disk either
// the old content or the new one is there.
func writeFile(path string, b []byte) error {
	tmp := path + ".new"
	if err := os.WriteFile(tmp, b, 0o600); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

// drop undoes an Add or carries out a Remove. The phone is disconnected in
// any case; an error means that it would be back after a restart.
func (m *Manager) drop(p *phone) error {
	// First, so that a crash in between does not bring the phone back. If
	// this fails, so does RemoveAll below.
	_ = os.Remove(m.recordFile(p))
	m.halt(p)
	m.mu.Lock()
	delete(m.phones, p.id)
	last := len(m.phones) == 0
	m.mu.Unlock()
	if g := m.gateway(); g != nil && p.link != nil {
		if err := g.remove(p.link); err != nil {
			m.logf("phones: %v", err)
		}
		p.link = nil
	}
	if last {
		m.closeGateway() // no phones: no open port
	}
	if err := os.RemoveAll(filepath.Join(m.opts.Dir, p.id)); err != nil {
		if _, serr := os.Lstat(m.recordFile(p)); !errors.Is(serr, os.ErrNotExist) {
			return fmt.Errorf("%w: %v", ErrNotForgotten, err)
		}
		m.logf("phones: removing the files of %s: %v", p.rec.Name, err)
	}
	return nil
}

// Remove disconnects a phone (by ID or name) and forgets it. Its entry in
// the panel stays until a panel user deletes it there. With ErrNotForgotten
// the phone is disconnected, but only until the next start.
func (m *Manager) Remove(idOrName string) (Phone, error) {
	m.change.Lock()
	defer m.change.Unlock()
	for _, p := range m.sorted() {
		if p.id != idOrName && !strings.EqualFold(p.rec.Name, idOrName) {
			continue
		}
		out := Phone{ID: p.id, Name: p.rec.Name, Addresses: p.rec.Addresses}
		m.mu.Lock()
		if p.node != nil {
			out.NodeID = p.node.State().NodeID
		}
		m.mu.Unlock()
		if err := m.drop(p); err != nil {
			return out, err
		}
		m.logf("phones: removed %s", p.rec.Name)
		return out, nil
	}
	return Phone{}, ErrNotFound
}

// Phone is a phone's state for the status API.
type Phone struct {
	ID        string         `json:"id"`
	Name      string         `json:"name"`
	NodeID    string         `json:"node_id,omitempty"`
	Addresses []netip.Prefix `json:"addresses"`
	// PendingApproval: a panel user has not let the phone in yet.
	PendingApproval bool `json:"pending_approval"`
	// Error is why the phone's node is not connected to the control plane.
	Error string `json:"error,omitempty"`
	// LastHandshake is when the phone's app last connected.
	LastHandshake time.Time `json:"last_handshake,omitzero"`
	// From is the address the app connected from.
	From    string `json:"from,omitempty"`
	RxBytes uint64 `json:"rx_bytes"`
	TxBytes uint64 `json:"tx_bytes"`
}

// Status is the gateway's state.
type Status struct {
	Port     uint16  `json:"port"`
	Endpoint string  `json:"endpoint,omitempty"`
	Phones   []Phone `json:"phones"`
}

func (m *Manager) settings() settings {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.set
}

func (m *Manager) saveSettings(s settings) error {
	if err := os.MkdirAll(m.opts.Dir, 0o700); err != nil {
		return err
	}
	b, err := json.MarshalIndent(s, "", "  ")
	if err != nil {
		return err
	}
	if err := writeFile(filepath.Join(m.opts.Dir, "settings.json"), append(b, '\n')); err != nil {
		return err
	}
	m.mu.Lock()
	m.set = s
	m.mu.Unlock()
	return nil
}

// Status returns every phone.
func (m *Manager) Status() Status {
	set := m.settings()
	st := Status{Port: m.opts.Port, Endpoint: set.Endpoint, Phones: []Phone{}}
	var wg map[string]peerStats
	if g := m.gateway(); g != nil {
		wg = g.stats()
	}
	for _, p := range m.sorted() {
		s := wg[p.pub.Hex()]
		ph := Phone{ID: p.id, Name: p.rec.Name, Addresses: p.rec.Addresses,
			LastHandshake: s.lastHandshake, From: s.endpoint, RxBytes: s.rx, TxBytes: s.tx}
		m.mu.Lock()
		n := p.node
		m.mu.Unlock()
		if n == nil {
			ph.Error = "not running (see meshd's log)"
		} else {
			cs := n.State()
			ph.NodeID, ph.PendingApproval, ph.Error = cs.NodeID, cs.PendingApproval, cs.LastError
		}
		st.Phones = append(st.Phones, ph)
	}
	return st
}

// wireguardConfig is the configuration the phone's app imports. Only mesh
// addresses go through the tunnel; the phone's other traffic does not.
func wireguardConfig(rec record, priv key.Private, gw key.Public, endpoint string) string {
	routes := []netip.Prefix{engine.CGNATPrefix, engine.MeshULAPrefix}
	var self []string
	for _, a := range rec.Addresses {
		self = append(self, a.String())
		inside := slices.ContainsFunc(routes, func(r netip.Prefix) bool { return r.Contains(a.Addr()) })
		if !inside { // the control plane uses a range of its own
			bits := 16
			if a.Addr().Is6() {
				bits = 48
			}
			routes = append(routes, netip.PrefixFrom(a.Addr(), bits).Masked())
		}
	}
	var allowed []string
	for _, r := range routes {
		allowed = append(allowed, r.String())
	}
	return fmt.Sprintf(`[Interface]
PrivateKey = %s
Address = %s
MTU = %d

[Peer]
PublicKey = %s
AllowedIPs = %s
Endpoint = %s
`, priv, strings.Join(self, ", "), engine.DefaultMTU, gw, strings.Join(allowed, ", "), endpoint)
}
