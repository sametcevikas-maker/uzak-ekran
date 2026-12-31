// Command meshd is the UzakEkran mesh VPN daemon: a WireGuard node that
// reaches its peers directly (NAT hole punching) or through a DERP relay.
//
// Usage:
//
//	meshd -config meshd.json   run the node
//	meshd genkey               print a new private key and its public key
//	meshd pubkey <private>     print the public key of a private key
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"net/netip"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/key"
	"uzek.local/meshd/control"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/internal/config"
	"uzek.local/meshd/ostun"
	"uzek.local/meshd/phones"
)

var version = "dev"

func main() {
	if len(os.Args) > 1 {
		switch os.Args[1] {
		case "genkey":
			k := key.NewPrivate()
			fmt.Printf("private_key: %s\npublic_key:  %s\n", k, k.Public())
			return
		case "pubkey":
			if len(os.Args) != 3 {
				log.Fatal("usage: meshd pubkey <base64 private key>")
			}
			k, err := key.ParsePrivate(os.Args[2])
			if err != nil {
				log.Fatal(err)
			}
			fmt.Println(k.Public())
			return
		case "version":
			fmt.Println(version)
			return
		}
	}

	configPath := flag.String("config", "meshd.json", "configuration file")
	verbose := flag.Bool("v", false, "verbose WireGuard log")
	flag.Parse()
	log.SetFlags(log.LstdFlags | log.Lmicroseconds)

	if err := run(*configPath, *verbose); err != nil {
		log.Fatal(err)
	}
}

func run(configPath string, verbose bool) error {
	cfg, err := config.Load(configPath)
	if err != nil {
		return err
	}
	if err := cfg.PrepareStateDir(); err != nil {
		return err
	}
	nodeKey, discoKey, err := cfg.Keys()
	if err != nil {
		return err
	}
	log.Printf("meshd %s starting", version)

	ctx, stop := signal.NotifyContext(context.Background(), syscall.SIGINT, syscall.SIGTERM)
	defer stop()

	lv := &live{tun: cfg.TUN}
	if cfg.StatusAddr != "" {
		srv := &http.Server{Addr: cfg.StatusAddr, Handler: hostCheck(cfg.StatusAddr, statusMux(lv)), ReadHeaderTimeout: 5 * time.Second}
		if ln, err := net.Listen("tcp", cfg.StatusAddr); err != nil {
			// The mesh works without it; meshctl and the agent's diagnostics do not.
			log.Printf("status API: %v (running without it)", err)
		} else {
			log.Printf("status API on http://%s/status", ln.Addr())
			go srv.Serve(ln)
			defer srv.Close()
		}
	}

	if cfg.ControlURL != "" {
		err = runControlled(ctx, cfg, nodeKey, discoKey, verbose, lv)
	} else {
		err = runStatic(ctx, cfg, nodeKey, discoKey, verbose, lv)
	}
	log.Print("shutting down")
	if errors.Is(err, context.Canceled) {
		return nil
	}
	return err
}

// runStatic runs with addresses and peers from the configuration file.
func runStatic(ctx context.Context, cfg *config.Config, nodeKey, discoKey key.Private, verbose bool, lv *live) error {
	addrs, err := cfg.Prefixes()
	if err != nil {
		return err
	}
	peers, err := cfg.ParsePeers()
	if err != nil {
		return err
	}
	e, tnet, err := newEngine(cfg, engine.Config{
		PrivateKey:        nodeKey,
		DiscoKey:          discoKey,
		ListenPort:        cfg.ListenPort,
		Addresses:         addrs,
		MTU:               cfg.MTU,
		HomeDERP:          cfg.DERPURL,
		DERPInsecure:      cfg.DERPInsecure,
		STUNServers:       cfg.STUNServers,
		ExcludeInterfaces: cfg.GetExcludeInterfaces(),
		Logf:              log.Printf,
		Verbose:           verbose,
	})
	if err != nil {
		return err
	}
	defer e.Close()
	log.Printf("node key %s, disco key %s, addresses %v", e.NodeKey(), e.DiscoKey(), addrs)

	ep := make([]engine.Peer, 0, len(peers))
	for _, p := range peers {
		ep = append(ep, engine.Peer{
			Name:       p.Name,
			NodeKey:    p.PublicKey,
			DiscoKey:   p.DiscoKey,
			AllowedIPs: p.AllowedIPs,
			DERP:       p.DERPURL,
			Endpoints:  p.Endpoints,
		})
	}
	if err := e.SetPeers(ep); err != nil {
		return err
	}
	lv.set(e, tnet)
	defer lv.set(nil, nil)
	<-ctx.Done()
	return nil
}

// runControlled gets addresses and peers from the control plane.
func runControlled(ctx context.Context, cfg *config.Config, nodeKey, discoKey key.Private, verbose bool, lv *live) error {
	var tokens control.TokenSource
	if cfg.TokenFile != "" {
		tokens = control.TokenFile(cfg.TokenFile)
		log.Printf("control plane %s (token from %s)", cfg.ControlURL, cfg.TokenFile)
	} else {
		enr := &control.Enroller{
			BaseURL:       cfg.ControlURL,
			HTTP:          &http.Client{Timeout: 30 * time.Second},
			StateDir:      cfg.StateDir,
			EnrollmentKey: cfg.EnrollmentKey,
			Hostname:      cfg.Hostname,
		}
		id, err := enr.NodeID()
		if err != nil {
			return err
		}
		tokens = enr
		log.Printf("control plane %s (node id %s)", cfg.ControlURL, id)
		if cfg.EnrollmentKey == "" {
			log.Printf("enrollment_key is empty: fine if the control plane already knows this node; a new node " +
				"needs a one-time key from the panel (set enrollment_key or UZEK_ENROLLMENT_KEY)")
		}
	}
	opts := control.Options{
		Version:      version,
		DERPURL:      cfg.DERPURL,
		DERPInsecure: cfg.DERPInsecure,
		STUNServers:  cfg.STUNServers,
		Engine: engine.Config{
			ListenPort:        cfg.ListenPort,
			MTU:               cfg.MTU,
			ExcludeInterfaces: cfg.GetExcludeInterfaces(),
			Logf:              log.Printf,
			Verbose:           verbose,
		},
		Logf: log.Printf,
	}
	defer runPhones(ctx, cfg, opts, lv)()

	opts.Client = &control.Client{BaseURL: cfg.ControlURL, Tokens: tokens}
	opts.NodeKey, opts.DiscoKey = nodeKey, discoKey
	opts.SaveNodeKey, opts.SaveDiscoKey = cfg.SaveNodeKey, cfg.SaveDiscoKey
	opts.StateDir = cfg.StateDir
	opts.Hostname, opts.OS = cfg.Hostname, runtime.GOOS
	opts.NewEngine = func(ec engine.Config) (*engine.Engine, error) {
		e, tnet, err := newEngine(cfg, ec)
		if err != nil {
			return nil, err
		}
		lv.set(e, tnet)
		return e, nil
	}
	opts.OnEngine = func(e *engine.Engine) {
		if e == nil {
			lv.set(nil, nil)
		}
	}
	n := control.New(opts)
	lv.setNode(n)
	return n.Run(ctx)
}

// runPhones serves the phones added on this computer; node is the template
// for their mesh nodes. The returned function waits until they are stopped.
func runPhones(ctx context.Context, cfg *config.Config, node control.Options, lv *live) (wait func()) {
	m, err := phones.New(phones.Options{
		Dir:        filepath.Join(cfg.StateDir, "phones"),
		ControlURL: cfg.ControlURL,
		Port:       cfg.PhonePort,
		Node:       node,
		Logf:       log.Printf,
	})
	if err != nil {
		// This computer's own mesh connection does not depend on them.
		log.Printf("%v (running without phones)", err)
		return func() {}
	}
	token, err := writeAdminToken(cfg.StateDir)
	if err != nil {
		log.Printf("phones: %v (phones cannot be added or removed)", err)
	}
	lv.setPhones(m, token)
	done := make(chan struct{})
	go func() {
		defer close(done)
		m.Run(ctx)
	}()
	return func() { <-done }
}

// newEngine starts an engine on meshd's own network stack or on a system
// TUN device, as configured. tnet is nil for a TUN device.
func newEngine(cfg *config.Config, ec engine.Config) (*engine.Engine, *netstack.Net, error) {
	if cfg.Userspace() {
		return engine.NewNetstack(ec)
	}
	mtu := ec.MTU
	if mtu <= 0 {
		mtu = engine.DefaultMTU
	}
	ec.MTU = mtu
	dev, router, err := ostun.Open(ostun.Options{
		Name:        cfg.TUN,
		MTU:         mtu,
		Firewall:    *cfg.WindowsFirewall,
		FirewallApp: cfg.WindowsFirewallApp,
		Logf:        log.Printf,
	})
	if err != nil {
		return nil, nil, err
	}
	name, _ := dev.Name()
	log.Printf("TUN device %s", name)
	ec.Router = router
	e, err := engine.New(ec, dev)
	return e, nil, err
}

// live is what the status API shows; the engine changes when the control
// plane rotates the node key.
type live struct {
	tun   string
	mu    sync.Mutex
	e     *engine.Engine
	tnet  *netstack.Net
	node  *control.Node
	speed *speedServer // of e

	phones     *phones.Manager // nil without a control plane
	adminToken string
}

func (l *live) set(e *engine.Engine, tnet *netstack.Net) {
	var speed *speedServer
	if e != nil {
		speed = startSpeedServer(e, tnet)
	}
	l.mu.Lock()
	old := l.speed
	l.e, l.tnet, l.speed = e, tnet, speed
	l.mu.Unlock()
	old.close()
}

func (l *live) setNode(n *control.Node) {
	l.mu.Lock()
	defer l.mu.Unlock()
	l.node = n
}

func (l *live) get() (*engine.Engine, *netstack.Net, *control.Node) {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.e, l.tnet, l.node
}

type statusResponse struct {
	*engine.Status
	TUN     string         `json:"tun"`
	Control *control.State `json:"control,omitempty"`
	Filter  *filterStats   `json:"filter,omitempty"`
}

// hostCheck answers only requests whose Host is a loopback name or the
// configured status address, so a web page cannot read the API through DNS
// rebinding.
func hostCheck(statusAddr string, h http.Handler) http.Handler {
	ownHost, _, _ := net.SplitHostPort(statusAddr)
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		host := r.Host
		if hh, _, err := net.SplitHostPort(host); err == nil {
			host = hh
		}
		host = strings.Trim(host, "[]")
		ok := strings.EqualFold(host, "localhost") || (ownHost != "" && host == strings.Trim(ownHost, "[]"))
		if ip, err := netip.ParseAddr(host); err == nil && ip.IsLoopback() {
			ok = true
		}
		if !ok {
			http.Error(w, "forbidden host", http.StatusForbidden)
			return
		}
		h.ServeHTTP(w, r)
	})
}

type filterStats struct {
	Accepted uint64 `json:"accepted"`
	Dropped  uint64 `json:"dropped"`
}

// statusMux serves the local API:
//
//	GET /status           engine (and control plane) status as JSON
//	GET /metrics          the same in the Prometheus text format
//	GET /ping?ip=<addr>   ICMP echo to a mesh address through the tunnel (userspace)
//	POST /speed?ip=<addr> speed test with a peer (speed.go)
//	/phones               phones that use the WireGuard app (phones.go)
func statusMux(lv *live) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /status", func(w http.ResponseWriter, r *http.Request) {
		e, _, n := lv.get()
		res := statusResponse{TUN: lv.tun}
		if e != nil {
			st := e.Status()
			res.Status = &st
		}
		if n != nil {
			cs := n.State()
			res.Control = &cs
			f := n.Filter()
			res.Filter = &filterStats{Accepted: f.Accepted.Load(), Dropped: f.Dropped.Load()}
		}
		w.Header().Set("Content-Type", "application/json")
		if e == nil {
			w.WriteHeader(http.StatusServiceUnavailable)
		}
		enc := json.NewEncoder(w)
		enc.SetIndent("", "  ")
		enc.Encode(res)
	})
	mux.HandleFunc("GET /metrics", func(w http.ResponseWriter, r *http.Request) {
		e, _, n := lv.get()
		var st *engine.Status
		if e != nil {
			s := e.Status()
			st = &s
		}
		var cs *control.State
		var fs *filterStats
		if n != nil {
			c := n.State()
			cs = &c
			f := n.Filter()
			fs = &filterStats{Accepted: f.Accepted.Load(), Dropped: f.Dropped.Load()}
		}
		w.Header().Set("Content-Type", "text/plain; version=0.0.4; charset=utf-8")
		writeMetrics(w, lv.tun, st, cs, fs)
	})
	mux.HandleFunc("GET /ping", func(w http.ResponseWriter, r *http.Request) {
		ip, err := netip.ParseAddr(r.URL.Query().Get("ip"))
		if err != nil {
			http.Error(w, "ip parameter required", http.StatusBadRequest)
			return
		}
		e, tnet, _ := lv.get()
		if tnet == nil {
			msg := "not connected yet"
			if e != nil {
				msg = "meshd uses a system TUN device; use the system ping"
			}
			http.Error(w, msg, http.StatusServiceUnavailable)
			return
		}
		rtt, err := ping(r.Context(), tnet, ip)
		w.Header().Set("Content-Type", "application/json")
		res := map[string]any{"ip": ip.String()}
		if err != nil {
			res["error"] = err.Error()
		} else {
			res["rtt_ms"] = float64(rtt.Microseconds()) / 1000
		}
		json.NewEncoder(w).Encode(res)
	})
	mux.HandleFunc("POST /speed", speedHandler(lv))
	registerPhones(mux, lv)
	return mux
}

// ping sends one ICMP echo request over the mesh and waits for the reply.
func ping(ctx context.Context, tnet *netstack.Net, dst netip.Addr) (time.Duration, error) {
	if !dst.Is4() {
		return 0, errors.New("only IPv4 ping is supported")
	}
	c, err := tnet.DialPingAddr(netip.Addr{}, dst)
	if err != nil {
		return 0, err
	}
	defer c.Close()
	// ICMP echo request: type 8, code 0, checksum, id, seq, payload.
	msg := []byte{8, 0, 0, 0, 0x55, 0x45, 0, 1, 'u', 'z', 'a', 'k'}
	sum := uint32(0)
	for i := 0; i < len(msg); i += 2 {
		sum += uint32(msg[i])<<8 | uint32(msg[i+1])
	}
	for sum > 0xffff {
		sum = sum>>16 + sum&0xffff
	}
	cs := ^uint16(sum)
	msg[2], msg[3] = byte(cs>>8), byte(cs)

	deadline := time.Now().Add(5 * time.Second)
	if d, ok := ctx.Deadline(); ok && d.Before(deadline) {
		deadline = d
	}
	c.SetDeadline(deadline)
	start := time.Now()
	if _, err := c.Write(msg); err != nil {
		return 0, err
	}
	buf := make([]byte, 1500)
	for {
		n, err := c.Read(buf)
		if err != nil {
			return 0, err
		}
		if n >= 8 && buf[0] == 0 { // echo reply
			return time.Since(start), nil
		}
	}
}
