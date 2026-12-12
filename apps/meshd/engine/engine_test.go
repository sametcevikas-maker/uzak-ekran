package engine

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"sync"
	"testing"
	"time"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/key"
	"uzek.local/meshd/magicbind"
)

// testDERP starts a DERP relay and a STUN responder on loopback.
func testDERP(t *testing.T) (derpURL, stunAddr string) {
	t.Helper()
	s := derpserver.NewServer(derpserver.Config{})
	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, s)
	hs := httptest.NewServer(mux)
	t.Cleanup(hs.Close)

	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	go s.RunSTUN(ctx, pc)
	return hs.URL + derpproto.Path, pc.LocalAddr().String()
}

type node struct {
	name string
	ip   netip.Addr
	e    *Engine
	net  *netstack.Net
}

func newNode(t *testing.T, name, ip, derpURL, stunAddr string) *node {
	t.Helper()
	addr := netip.MustParseAddr(ip)
	e, tnet, err := NewNetstack(Config{
		PrivateKey:      key.NewPrivate(),
		DiscoKey:        key.NewPrivate(),
		Addresses:       []netip.Prefix{netip.PrefixFrom(addr, 32)},
		HomeDERP:        derpURL,
		STUNServers:     []string{stunAddr},
		IncludeLoopback: true,
		Logf: func(f string, a ...any) {
			t.Logf("%s %s: %s", time.Now().Format("05.000"), name, fmt.Sprintf(f, a...))
		},
	})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { e.Close() })
	return &node{name: name, ip: addr, e: e, net: tnet}
}

// mesh tells every node about every other one. Only keys and the shared
// DERP server are configured: direct paths must be discovered.
func mesh(t *testing.T, nodes ...*node) {
	t.Helper()
	for _, n := range nodes {
		var peers []Peer
		for _, o := range nodes {
			if o == n {
				continue
			}
			peers = append(peers, Peer{
				Name:       o.name,
				NodeKey:    o.e.NodeKey(),
				DiscoKey:   o.e.DiscoKey(),
				AllowedIPs: []netip.Prefix{netip.PrefixFrom(o.ip, 32)},
			})
		}
		if err := n.e.SetPeers(peers); err != nil {
			t.Fatal(err)
		}
	}
}

func serveEcho(t *testing.T, n *node, port int) {
	t.Helper()
	ln, err := n.net.ListenTCP(&net.TCPAddr{IP: n.ip.AsSlice(), Port: port})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { ln.Close() })
	go func() {
		for {
			c, err := ln.Accept()
			if err != nil {
				return
			}
			go func() {
				defer c.Close()
				io.Copy(c, c)
			}()
		}
	}()
}

// echo sends msg to dst's echo server over the mesh and checks the reply.
func echo(t *testing.T, from, to *node, port int, msg []byte) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	c, err := from.net.DialContextTCPAddrPort(ctx, netip.AddrPortFrom(to.ip, uint16(port)))
	if err != nil {
		t.Fatalf("%s -> %s: dial: %v", from.name, to.name, err)
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(15 * time.Second))
	if _, err := c.Write(msg); err != nil {
		t.Fatal(err)
	}
	got := make([]byte, len(msg))
	if _, err := io.ReadFull(c, got); err != nil {
		t.Fatalf("%s -> %s: read: %v", from.name, to.name, err)
	}
	if !bytes.Equal(got, msg) {
		t.Fatal("echo mismatch")
	}
}

func waitPath(t *testing.T, from, to *node, want string, within time.Duration, traffic func()) time.Duration {
	t.Helper()
	start := time.Now()
	for {
		if got := from.e.Bind().PeerPath(to.e.NodeKey()); got == want {
			return time.Since(start)
		}
		if time.Since(start) > within {
			t.Fatalf("%s -> %s: path is %q after %v, want %q\nstatus: %+v",
				from.name, to.name, from.e.Bind().PeerPath(to.e.NodeKey()), within, want, from.e.Status())
		}
		if traffic != nil {
			traffic()
		}
		time.Sleep(50 * time.Millisecond)
	}
}

func TestDirectPathIsDiscovered(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	a := newNode(t, "a", "100.64.0.1", derpURL, stunAddr)
	b := newNode(t, "b", "100.64.0.2", derpURL, stunAddr)
	mesh(t, a, b)
	serveEcho(t, b, 80)
	serveEcho(t, a, 80)

	// The first packets go through DERP while discovery runs.
	echo(t, a, b, 80, []byte("merhaba b"))
	d := waitPath(t, a, b, magicbind.PathDirect, 10*time.Second, func() { echo(t, a, b, 80, []byte("ping")) })
	t.Logf("a -> b direct after %v", d)
	waitPath(t, b, a, magicbind.PathDirect, 10*time.Second, func() { echo(t, b, a, 80, []byte("ping")) })

	// A larger transfer over the direct path.
	big := bytes.Repeat([]byte("uzak-ekran "), 50_000)
	echo(t, a, b, 80, big)

	st := a.e.Status()
	if len(st.Peers) != 1 || st.Peers[0].Path != magicbind.PathDirect || st.Peers[0].LastHandshake.IsZero() {
		t.Fatalf("unexpected status: %+v", st)
	}
	if st.Peers[0].TxBytes == 0 || st.Peers[0].RxBytes == 0 {
		t.Fatalf("no WireGuard traffic counted: %+v", st.Peers[0])
	}
	if len(st.Endpoints) == 0 {
		t.Fatal("no local endpoints")
	}
}

func TestDERPOnlyWhenUDPIsBlocked(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	a := newNode(t, "a", "100.64.0.1", derpURL, stunAddr)
	b := newNode(t, "b", "100.64.0.2", derpURL, stunAddr)
	a.e.Bind().SetDirectBlocked(true)
	b.e.Bind().SetDirectBlocked(true)
	mesh(t, a, b)
	serveEcho(t, b, 80)

	big := bytes.Repeat([]byte("derp "), 40_000)
	echo(t, a, b, 80, big)
	time.Sleep(magicbind.DiscoveryInterval + time.Second)
	echo(t, a, b, 80, []byte("hala derp"))
	if p := a.e.Bind().PeerPath(b.e.NodeKey()); p != magicbind.PathDERP {
		t.Fatalf("path = %q, want derp", p)
	}
}

// TestFailoverToDERPAndBack measures how long traffic stops when the direct
// path breaks (roadmap goal: DERP fallback under 2 s) and checks that the
// direct path comes back.
func TestFailoverToDERPAndBack(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	a := newNode(t, "a", "100.64.0.1", derpURL, stunAddr)
	b := newNode(t, "b", "100.64.0.2", derpURL, stunAddr)
	mesh(t, a, b)
	serveEcho(t, b, 80)

	echo(t, a, b, 80, []byte("ilk"))
	waitPath(t, a, b, magicbind.PathDirect, 10*time.Second, func() { echo(t, a, b, 80, []byte("ping")) })

	// A steady UDP stream a -> b over the mesh, one datagram every 20 ms.
	dst := netip.AddrPortFrom(b.ip, 9000)
	rx, err := b.net.ListenUDPAddrPort(dst)
	if err != nil {
		t.Fatal(err)
	}
	defer rx.Close()
	tx, err := a.net.DialUDPAddrPort(netip.AddrPort{}, dst)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Close()

	var mu sync.Mutex
	var arrivals []time.Time
	go func() {
		buf := make([]byte, 64)
		for {
			if _, err := rx.Read(buf); err != nil {
				return
			}
			mu.Lock()
			arrivals = append(arrivals, time.Now())
			mu.Unlock()
		}
	}()
	stop := make(chan struct{})
	done := make(chan struct{})
	go func() {
		defer close(done)
		tk := time.NewTicker(20 * time.Millisecond)
		defer tk.Stop()
		for {
			select {
			case <-stop:
				return
			case <-tk.C:
				tx.Write([]byte("veri"))
			}
		}
	}()

	time.Sleep(time.Second)
	breakAt := time.Now()
	a.e.Bind().SetDirectBlocked(true)
	b.e.Bind().SetDirectBlocked(true)
	waitPath(t, a, b, magicbind.PathDERP, 5*time.Second, nil)
	time.Sleep(2 * time.Second)

	// Measure the outage around the break.
	mu.Lock()
	var gap time.Duration
	prev := breakAt
	for _, at := range arrivals {
		if at.Before(breakAt) {
			continue
		}
		if d := at.Sub(prev); d > gap {
			gap = d
		}
		prev = at
	}
	mu.Unlock()
	t.Logf("direct -> DERP fallback: longest gap in the stream %v", gap.Round(time.Millisecond))
	if gap > 2*time.Second {
		t.Fatalf("traffic stopped for %v when the direct path broke, want < 2s", gap)
	}

	// The path heals when UDP works again.
	a.e.Bind().SetDirectBlocked(false)
	b.e.Bind().SetDirectBlocked(false)
	d := waitPath(t, a, b, magicbind.PathDirect, 3*magicbind.DiscoveryInterval+2*time.Second, nil)
	t.Logf("DERP -> direct recovery after %v", d.Round(time.Millisecond))
	close(stop)
	<-done
}

// TestWatchdogLeavesPathThatDropsWireGuard covers a direct path that passes
// discovery but not WireGuard (a broken middlebox, or someone relaying
// Pings and dropping data): traffic must move to DERP.
func TestWatchdogLeavesPathThatDropsWireGuard(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	a := newNode(t, "a", "100.64.0.1", derpURL, stunAddr)
	b := newNode(t, "b", "100.64.0.2", derpURL, stunAddr)
	mesh(t, a, b)
	serveEcho(t, b, 80)
	echo(t, a, b, 80, []byte("ilk"))
	waitPath(t, a, b, magicbind.PathDirect, 10*time.Second, func() { echo(t, a, b, 80, []byte("ping")) })

	a.e.Bind().SetDirectWireGuardBlocked(true)
	b.e.Bind().SetDirectWireGuardBlocked(true)
	start := time.Now()
	t.Logf("%s WireGuard blocked on direct paths", start.Format("05.000"))
	// WireGuard notices the silence after 15 s and re-handshakes every 5 s;
	// the watchdog gives up on the direct path after one unanswered one.
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	c, err := a.net.DialContextTCPAddrPort(ctx, netip.AddrPortFrom(b.ip, 80))
	if err != nil {
		t.Fatalf("dial after blocking WireGuard on the direct path: %v", err)
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(45 * time.Second))
	msg := []byte("derp uzerinden")
	if _, err := c.Write(msg); err != nil {
		t.Fatal(err)
	}
	got := make([]byte, len(msg))
	if _, err := io.ReadFull(c, got); err != nil {
		t.Fatalf("no traffic after the direct path broke: %v", err)
	}
	t.Logf("watchdog: traffic back over DERP after %v", time.Since(start).Round(time.Second))
	if p := a.e.Bind().PeerPath(b.e.NodeKey()); p != magicbind.PathDERP {
		t.Fatalf("path = %q, want derp", p)
	}
}

func TestPeerRemovalAndReAdd(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	a := newNode(t, "a", "100.64.0.1", derpURL, stunAddr)
	b := newNode(t, "b", "100.64.0.2", derpURL, stunAddr)
	mesh(t, a, b)
	serveEcho(t, b, 80)
	echo(t, a, b, 80, []byte("bir"))

	if err := a.e.SetPeers(nil); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	if c, err := a.net.DialContextTCPAddrPort(ctx, netip.AddrPortFrom(b.ip, 80)); err == nil {
		c.Close()
		t.Fatal("dial succeeded to a removed peer")
	}
	mesh(t, a, b)
	echo(t, a, b, 80, []byte("iki"))
}

func TestThreeNodeMesh(t *testing.T) {
	derpURL, stunAddr := testDERP(t)
	nodes := []*node{
		newNode(t, "a", "100.64.0.1", derpURL, stunAddr),
		newNode(t, "b", "100.64.0.2", derpURL, stunAddr),
		newNode(t, "c", "100.64.0.3", derpURL, stunAddr),
	}
	mesh(t, nodes...)
	for _, n := range nodes {
		serveEcho(t, n, 80)
	}
	for _, from := range nodes {
		for _, to := range nodes {
			if from != to {
				echo(t, from, to, 80, []byte(from.name+"->"+to.name))
			}
		}
	}
}
