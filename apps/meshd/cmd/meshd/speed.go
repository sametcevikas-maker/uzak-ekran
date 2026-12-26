package main

import (
	"context"
	"encoding/json"
	"errors"
	"log"
	"net"
	"net/http"
	"net/netip"
	"sync"
	"time"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/meshd/engine"
	"uzek.local/meshd/speedtest"
)

// speedHeader must be on requests that start a speed test. A web page
// cannot add it to a request to another origin without this API's consent
// (CORS), so it cannot start tests behind the user's back.
const speedHeader = "X-Uzak-Mesh"

// speedServer answers peers' speed tests on the engine's mesh address, for
// as long as the engine runs.
type speedServer struct {
	stop chan struct{}
	done chan struct{}
}

func startSpeedServer(e *engine.Engine, tnet *netstack.Net) *speedServer {
	s := &speedServer{stop: make(chan struct{}), done: make(chan struct{})}
	addr, ok := meshIPv4(e)
	if !ok {
		close(s.done)
		return s
	}
	go func() {
		defer close(s.done)
		srv := &speedtest.Server{Allowed: e.IsPeerAddr}
		for wait := time.Second; ; wait = min(2*wait, time.Minute) {
			pc, err := listenMeshUDP(tnet, netip.AddrPortFrom(addr, speedtest.Port))
			if err != nil {
				if wait == time.Second {
					log.Printf("speed test: %v (retrying)", err)
				}
			} else {
				var once sync.Once
				closed := make(chan struct{})
				go func() {
					select {
					case <-s.stop:
					case <-closed:
					}
					once.Do(func() { pc.Close() })
				}()
				srv.Serve(pc)
				close(closed)
				once.Do(func() { pc.Close() })
			}
			select {
			case <-s.stop:
				return
			case <-time.After(wait):
			}
		}
	}()
	return s
}

func (s *speedServer) close() {
	if s == nil {
		return
	}
	close(s.stop)
	<-s.done
}

func meshIPv4(e *engine.Engine) (netip.Addr, bool) {
	for _, p := range e.Addresses() {
		if p.Addr().Is4() {
			return p.Addr(), true
		}
	}
	return netip.Addr{}, false
}

// listenMeshUDP opens a UDP socket on a mesh address, in meshd's own
// network stack or in the system's (tnet nil).
func listenMeshUDP(tnet *netstack.Net, addr netip.AddrPort) (net.PacketConn, error) {
	if tnet != nil {
		return tnet.ListenUDPAddrPort(addr)
	}
	c, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(addr))
	if err != nil {
		return nil, err
	}
	_ = c.SetReadBuffer(4 << 20)
	_ = c.SetWriteBuffer(4 << 20)
	return c, nil
}

// speedHandler serves POST /speed?ip=<peer's mesh address>: a speed test
// (about 15 seconds) and its result as JSON.
func speedHandler(lv *live) http.HandlerFunc {
	var running sync.Mutex
	return func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get(speedHeader) == "" {
			http.Error(w, speedHeader+" header required", http.StatusForbidden)
			return
		}
		ip, err := netip.ParseAddr(r.URL.Query().Get("ip"))
		if err != nil || !ip.Is4() {
			http.Error(w, "ip parameter (a peer's mesh IPv4 address) required", http.StatusBadRequest)
			return
		}
		e, tnet, _ := lv.get()
		if e == nil {
			http.Error(w, "not connected yet", http.StatusServiceUnavailable)
			return
		}
		if !e.IsPeerAddr(ip) {
			http.Error(w, "no peer has this address", http.StatusNotFound)
			return
		}
		self, ok := meshIPv4(e)
		if !ok {
			http.Error(w, "this node has no mesh IPv4 address", http.StatusServiceUnavailable)
			return
		}
		if !running.TryLock() {
			http.Error(w, "a speed test is already running", http.StatusConflict)
			return
		}
		defer running.Unlock()
		pc, err := listenMeshUDP(tnet, netip.AddrPortFrom(self, 0))
		if err != nil {
			http.Error(w, err.Error(), http.StatusInternalServerError)
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), time.Minute)
		defer cancel()
		res, err := speedtest.Run(ctx, pc, netip.AddrPortFrom(ip, speedtest.Port))
		if err != nil {
			code := http.StatusBadGateway
			if errors.Is(err, speedtest.ErrBusy) {
				code = http.StatusConflict
			}
			http.Error(w, err.Error(), code)
			return
		}
		out := struct {
			*speedtest.Result
			IP   string `json:"ip"`
			Path string `json:"path"`
			Addr string `json:"addr,omitempty"`
		}{Result: res, IP: ip.String()}
		out.Path, out.Addr = e.PathTo(ip)
		w.Header().Set("Content-Type", "application/json")
		json.NewEncoder(w).Encode(out)
	}
}
