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
	"syscall"
	"time"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/internal/config"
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
	nodeKey, discoKey, err := cfg.Keys()
	if err != nil {
		return err
	}
	addrs, err := cfg.Prefixes()
	if err != nil {
		return err
	}
	peers, err := cfg.ParsePeers()
	if err != nil {
		return err
	}

	log.Printf("meshd %s starting", version)
	e, tnet, err := engine.NewNetstack(engine.Config{
		PrivateKey:   nodeKey,
		DiscoKey:     discoKey,
		ListenPort:   cfg.ListenPort,
		Addresses:    addrs,
		MTU:          cfg.MTU,
		HomeDERP:     cfg.DERPURL,
		DERPInsecure: cfg.DERPInsecure,
		STUNServers:  cfg.STUNServers,
		Logf:         log.Printf,
		Verbose:      verbose,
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

	if cfg.StatusAddr != "" {
		srv := &http.Server{Addr: cfg.StatusAddr, Handler: statusMux(e, tnet), ReadHeaderTimeout: 5 * time.Second}
		ln, err := net.Listen("tcp", cfg.StatusAddr)
		if err != nil {
			return fmt.Errorf("status API: %w", err)
		}
		log.Printf("status API on http://%s/status", ln.Addr())
		go srv.Serve(ln)
		defer srv.Close()
	}

	sig := make(chan os.Signal, 1)
	signal.Notify(sig, syscall.SIGINT, syscall.SIGTERM)
	<-sig
	log.Print("shutting down")
	return nil
}

// statusMux serves the local API:
//
//	GET /status           engine status as JSON
//	GET /ping?ip=<addr>   ICMP echo to a mesh address through the tunnel
func statusMux(e *engine.Engine, tnet *netstack.Net) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /status", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		enc := json.NewEncoder(w)
		enc.SetIndent("", "  ")
		enc.Encode(e.Status())
	})
	mux.HandleFunc("GET /ping", func(w http.ResponseWriter, r *http.Request) {
		ip, err := netip.ParseAddr(r.URL.Query().Get("ip"))
		if err != nil {
			http.Error(w, "ip parameter required", http.StatusBadRequest)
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
