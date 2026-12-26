package magicbind

import (
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/key"
)

// relay is a DERP server behind a TCP proxy that can go silent, like a
// connection whose network is gone: nothing arrives and nothing is reset.
type relay struct {
	url   string
	conns atomic.Int32

	mu     sync.Mutex
	silent map[net.Conn]bool
	open   []net.Conn
}

func newRelay(t *testing.T) *relay {
	t.Helper()
	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, derpserver.NewServer(derpserver.Config{}))
	hs := httptest.NewServer(mux)
	t.Cleanup(hs.Close)
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { ln.Close() })
	r := &relay{url: "http://" + ln.Addr().String() + derpproto.Path, silent: make(map[net.Conn]bool)}
	go func() {
		for {
			c, err := ln.Accept()
			if err != nil {
				return
			}
			s, err := net.Dial("tcp4", hs.Listener.Addr().String())
			if err != nil {
				c.Close()
				return
			}
			r.conns.Add(1)
			r.mu.Lock()
			r.open = append(r.open, c)
			r.mu.Unlock()
			pipe := func(dst, src net.Conn) {
				buf := make([]byte, 4096)
				for {
					n, err := src.Read(buf)
					if err != nil {
						return
					}
					r.mu.Lock()
					silent := r.silent[c]
					r.mu.Unlock()
					if !silent {
						dst.Write(buf[:n])
					}
				}
			}
			go pipe(s, c)
			go pipe(c, s)
			t.Cleanup(func() { c.Close(); s.Close() })
		}
	}()
	return r
}

// goSilent makes the connections that are open now lose everything.
func (r *relay) goSilent() {
	r.mu.Lock()
	defer r.mu.Unlock()
	for _, c := range r.open {
		r.silent[c] = true
	}
}

func bindWithRelay(t *testing.T, r *relay) (*Bind, *derpConn) {
	t.Helper()
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate(), HomeDERP: r.url, Logf: t.Logf})
	t.Cleanup(b.Shutdown)
	b.mu.Lock()
	d := b.derps[r.url]
	b.mu.Unlock()
	waitConns(t, r, d, 1, 5*time.Second)
	return b, d
}

// waitConns waits until d is connected over the n'th connection to r.
func waitConns(t *testing.T, r *relay, d *derpConn, n int32, within time.Duration) time.Duration {
	t.Helper()
	start := time.Now()
	for time.Since(start) < within {
		if r.conns.Load() == n && d.isConnected() {
			return time.Since(start)
		}
		time.Sleep(5 * time.Millisecond)
	}
	t.Fatalf("after %v: %d connections (want %d), connected %v", within, r.conns.Load(), n, d.isConnected())
	return 0
}

var (
	loopback = netip.MustParseAddr("127.0.0.1")
	newAddr  = netip.MustParseAddr("172.20.10.2")
)

func TestDERPReconnectsWhenItsAddressIsGone(t *testing.T) {
	r := newRelay(t)
	_, d := bindWithRelay(t, r)
	r.goSilent()
	d.networkChanged([]netip.Addr{newAddr}) // 127.0.0.1 is no longer ours
	t.Logf("reconnected after %v", waitConns(t, r, d, 2, time.Second))
}

func TestDERPReconnectsWhenItStopsAnsweringAfterANetworkChange(t *testing.T) {
	r := newRelay(t)
	_, d := bindWithRelay(t, r)
	r.goSilent()
	d.networkChanged([]netip.Addr{loopback, newAddr})
	t.Logf("reconnected after %v", waitConns(t, r, d, 2, derpProbeTimeout+time.Second))
}

func TestDERPConnectionThatStillWorksSurvivesANetworkChange(t *testing.T) {
	r := newRelay(t)
	_, d := bindWithRelay(t, r)
	d.networkChanged([]netip.Addr{loopback, newAddr})
	time.Sleep(derpProbeTimeout + 300*time.Millisecond)
	if n := r.conns.Load(); n != 1 || !d.isConnected() {
		t.Fatalf("%d connections, connected %v: a working relay connection was dropped", n, d.isConnected())
	}
}

func TestNetworkChangeEndsTheRetryWait(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	addr := ln.Addr().String()
	ln.Close() // nobody answers there: the wait between attempts grows
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate(), HomeDERP: "http://" + addr + derpproto.Path})
	defer b.Shutdown()
	time.Sleep(1700 * time.Millisecond) // attempts at 0, 0.1, 0.3, 0.7, 1.5 s; the next at 3.1 s
	ln, err = net.Listen("tcp4", addr)
	if err != nil {
		t.Skip("port taken meanwhile")
	}
	defer ln.Close()
	accepted := make(chan struct{})
	go func() {
		if c, err := ln.Accept(); err == nil {
			c.Close()
			close(accepted)
		}
	}()
	b.mu.Lock()
	d := b.derps["http://"+addr+derpproto.Path]
	b.mu.Unlock()
	d.networkChanged([]netip.Addr{loopback})
	select {
	case <-accepted:
	case <-time.After(700 * time.Millisecond):
		t.Fatal("still waiting for the next retry after the network changed")
	}
}

func TestTokenBucketLetsARoamingPeersMessagesThrough(t *testing.T) {
	p := newPeer(key.NewPrivate().Public(), nil)
	now := time.Now()
	n := 0
	for i := range 20 { // two seconds of CallMeMaybes, ten a second
		if p.callMeMaybes.allow(now.Add(time.Duration(i) * 100 * time.Millisecond)) {
			n++
		}
	}
	if n < 4 || n > 6 {
		t.Fatalf("%d of 20 CallMeMaybes handled, want the burst of 4 and one a second", n)
	}
}

func TestSTUNUsesTheAddressFoundLastTime(t *testing.T) {
	pc, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()
	const srv = "stun.invalid:3478" // never resolves
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate(), STUNServers: []string{srv}})
	defer b.Shutdown()
	b.stunAddrs[srv] = pc.LocalAddr().(*net.UDPAddr).AddrPort()
	if _, _, err := b.Open(0); err != nil {
		t.Fatal(err)
	}
	pc.SetReadDeadline(time.Now().Add(2 * time.Second))
	if _, _, err := pc.ReadFrom(make([]byte, 1500)); err != nil {
		t.Fatalf("no STUN request while the name does not resolve: %v", err)
	}
}
