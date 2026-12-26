package magicbind

import (
	"net"
	"net/netip"
	"runtime"
	"testing"
	"time"

	"golang.zx2c4.com/wireguard/conn"

	"uzek.local/derp/key"
	"uzek.local/meshd/disco"
)

// testPeer is a fake peer with its own disco key and UDP socket.
type testPeer struct {
	node, disco key.Private
	shared      key.Shared // with the bind's disco key
	conn        *net.UDPConn
}

func openBind(t *testing.T) (*Bind, netip.AddrPort) {
	t.Helper()
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate()})
	t.Cleanup(b.Shutdown)
	fns, port, err := b.Open(0)
	if err != nil {
		t.Fatal(err)
	}
	// Drain WireGuard-bound packets like wireguard-go would.
	for _, fn := range fns {
		go func() {
			bufs := [][]byte{make([]byte, 2048)}
			sizes := []int{0}
			eps := make([]conn.Endpoint, 1)
			for {
				if _, err := fn(bufs, sizes, eps); err != nil {
					return
				}
			}
		}()
	}
	return b, netip.AddrPortFrom(netip.MustParseAddr("127.0.0.1"), port)
}

func newTestPeer(t *testing.T, b *Bind) *testPeer {
	t.Helper()
	tp := &testPeer{node: key.NewPrivate(), disco: key.NewPrivate()}
	sh, err := tp.disco.Shared(b.DiscoKey())
	if err != nil {
		t.Fatal(err)
	}
	tp.shared = sh
	c, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { c.Close() })
	tp.conn = c
	b.SetPeers([]PeerConfig{{NodeKey: tp.node.Public(), DiscoKey: tp.disco.Public()}})
	return tp
}

// pongs counts Pongs arriving within d.
func (tp *testPeer) pongs(t *testing.T, d time.Duration) int {
	t.Helper()
	n := 0
	buf := make([]byte, 2048)
	tp.conn.SetReadDeadline(time.Now().Add(d))
	for {
		m, err := tp.conn.Read(buf)
		if err != nil {
			return n
		}
		msg, err := disco.Open(&tp.shared, buf[:m])
		if err != nil {
			continue
		}
		if _, ok := msg.(*disco.Pong); ok {
			n++
		}
	}
}

func TestReplayedOrStalePingsAreIgnored(t *testing.T) {
	b, addr := openBind(t)
	tp := newTestPeer(t, b)

	ping := disco.Seal(&tp.shared, tp.disco.Public(), &disco.Ping{TxID: disco.NewTxID(), NodeKey: tp.node.Public(), Sent: time.Now()})
	tp.conn.WriteToUDPAddrPort(ping, addr)
	if n := tp.pongs(t, time.Second); n != 1 {
		t.Fatalf("fresh ping: %d pongs, want 1", n)
	}
	tp.conn.WriteToUDPAddrPort(ping, addr) // replay
	if n := tp.pongs(t, 300*time.Millisecond); n != 0 {
		t.Fatalf("replayed ping answered %d times", n)
	}
	stale := disco.Seal(&tp.shared, tp.disco.Public(), &disco.Ping{TxID: disco.NewTxID(), NodeKey: tp.node.Public(), Sent: time.Now().Add(-2 * PingMaxAge)})
	tp.conn.WriteToUDPAddrPort(stale, addr)
	if n := tp.pongs(t, 300*time.Millisecond); n != 0 {
		t.Fatalf("stale ping answered %d times", n)
	}
	// A Ping naming another node key is not answered.
	other := disco.Seal(&tp.shared, tp.disco.Public(), &disco.Ping{TxID: disco.NewTxID(), NodeKey: key.NewPrivate().Public(), Sent: time.Now()})
	tp.conn.WriteToUDPAddrPort(other, addr)
	if n := tp.pongs(t, 300*time.Millisecond); n != 0 {
		t.Fatalf("ping for another node key answered %d times", n)
	}
}

func TestPingRateLimit(t *testing.T) {
	b, addr := openBind(t)
	tp := newTestPeer(t, b)
	for i := 0; i < 200; i++ {
		ping := disco.Seal(&tp.shared, tp.disco.Public(), &disco.Ping{TxID: disco.NewTxID(), NodeKey: tp.node.Public(), Sent: time.Now()})
		tp.conn.WriteToUDPAddrPort(ping, addr)
	}
	if n := tp.pongs(t, time.Second); n > int(pingBurst)+int(pingRate)+5 {
		t.Fatalf("%d pongs for a burst of 200 pings, want at most about %v", n, pingBurst+pingRate)
	}
}

// A Pong is accepted only from the address the Ping went to.
func TestPongMustComeFromPingedAddress(t *testing.T) {
	b, _ := openBind(t)
	tp := newTestPeer(t, b)
	target := netip.MustParseAddrPort(tp.conn.LocalAddr().String())

	b.sendPing(tp.node.Public(), target)
	buf := make([]byte, 2048)
	tp.conn.SetReadDeadline(time.Now().Add(time.Second))
	n, from, err := tp.conn.ReadFromUDPAddrPort(buf)
	if err != nil {
		t.Fatal(err)
	}
	msg, err := disco.Open(&tp.shared, buf[:n])
	if err != nil {
		t.Fatal(err)
	}
	ping := msg.(*disco.Ping)
	pong := disco.Seal(&tp.shared, tp.disco.Public(), &disco.Pong{TxID: ping.TxID})

	// Delivered from a different address: ignored.
	b.handleDisco(pong, discoSource{udp: netip.MustParseAddrPort("127.0.0.1:9")})
	if b.PeerPath(tp.node.Public()) == PathDirect || b.Status().Peers[0].Addr.IsValid() {
		t.Fatal("pong from an unexpected address was accepted")
	}
	// From the pinged address: accepted.
	tp.conn.WriteToUDPAddrPort(pong, netip.AddrPortFrom(netip.MustParseAddr("127.0.0.1"), from.Port()))
	deadline := time.Now().Add(time.Second)
	for {
		b.mu.Lock()
		_, ok := b.peers[tp.node.Public()].directAddr(time.Now())
		b.mu.Unlock()
		if ok {
			break
		}
		if time.Now().After(deadline) {
			t.Fatal("pong from the pinged address was not accepted")
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func TestLowOrderDiscoKeyIsRefused(t *testing.T) {
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate()})
	defer b.Shutdown()
	k := key.NewPrivate().Public()
	b.SetPeers([]PeerConfig{{NodeKey: k, DiscoKey: key.Public{1}}})
	b.sendPing(k, netip.MustParseAddrPort("127.0.0.1:9")) // must not panic
	b.discover(k)
	if b.peers[k].hasDisco {
		t.Fatal("low-order disco key accepted")
	}
}

func TestSharedDiscoKeyGivesNoDirectPath(t *testing.T) {
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate()})
	defer b.Shutdown()
	victim, attacker := key.NewPrivate().Public(), key.NewPrivate().Public()
	disco := key.NewPrivate().Public()
	b.SetPeers([]PeerConfig{{NodeKey: victim, DiscoKey: disco}})
	b.mu.Lock()
	if !b.peers[victim].hasDisco {
		b.mu.Unlock()
		t.Fatal("victim has no disco")
	}
	b.mu.Unlock()
	// Another node claims the same disco key.
	b.SetPeers([]PeerConfig{{NodeKey: victim, DiscoKey: disco}, {NodeKey: attacker, DiscoKey: disco}})
	b.mu.Lock()
	if b.peers[victim].hasDisco || b.peers[attacker].hasDisco || b.byDisco[disco] != nil {
		b.mu.Unlock()
		t.Fatal("shared disco key still routes path messages")
	}
	b.mu.Unlock()
	// The attacker leaves: the victim gets its direct path machinery back.
	b.SetPeers([]PeerConfig{{NodeKey: victim, DiscoKey: disco}})
	b.mu.Lock()
	defer b.mu.Unlock()
	if !b.peers[victim].hasDisco || b.byDisco[disco] != b.peers[victim] {
		t.Fatal("disco not restored")
	}
}

// TestExcludedInterface tests the interface name pattern matching.
func TestExcludedInterface(t *testing.T) {
	cases := []struct {
		name     string
		iface    string
		patterns []string
		want     bool
	}{
		// Windows patterns
		{"vEthernet (WSL)", "vEthernet (WSL)", []string{"vEthernet (WSL*"}, true},
		{"vEthernet (WSL (Hyper-V firewall))", "vEthernet (WSL (Hyper-V firewall))", []string{"vEthernet (WSL*"}, true},
		{"vEthernet (Default Switch)", "vEthernet (Default Switch)", []string{"vEthernet (Default Switch)"}, true},
		{"vEthernet (DockerNAT)", "vEthernet (DockerNAT)", []string{"vEthernet (DockerNAT)"}, true},
		{"vEthernet (External) - should NOT match", "vEthernet (External)", []string{"vEthernet (WSL*", "vEthernet (Default Switch)", "vEthernet (DockerNAT)"}, false},
		{"Ethernet - should NOT match", "Ethernet", []string{"vEthernet (WSL*"}, false},
		{"Wi-Fi - should NOT match", "Wi-Fi", []string{"vEthernet (WSL*"}, false},

		// Linux patterns
		{"docker0", "docker0", []string{"docker*"}, true},
		{"docker1", "docker1", []string{"docker*"}, true},
		{"br-abc", "br-abc", []string{"br-*"}, true},
		{"br-123", "br-123", []string{"br-*"}, true},
		{"veth123", "veth123", []string{"veth*"}, true},
		{"virbr0", "virbr0", []string{"virbr*"}, true},
		{"cni0", "cni0", []string{"cni*"}, true},
		{"flannel.1", "flannel.1", []string{"flannel*"}, true},
		{"eth0 - should NOT match", "eth0", []string{"docker*", "br-*", "veth*"}, false},
		{"ens33 - should NOT match", "ens33", []string{"docker*", "br-*"}, false},

		// Case insensitivity
		{"DOCKER0", "DOCKER0", []string{"docker*"}, true},
		{"Docker0", "Docker0", []string{"docker*"}, true},
		{"VETH123", "VETH123", []string{"veth*"}, true},

		// Empty patterns = no exclusion
		{"empty patterns", "docker0", []string{}, false},
		{"nil patterns", "docker0", nil, false},

		// Wildcard only
		{"wildcard only", "anything", []string{"*"}, true},

		// Complex patterns
		{"prefix only", "docker0", []string{"docker"}, false}, // exact match only
		{"prefix only match", "docker", []string{"docker"}, true},
		{"middle wildcard", "br-abc-def", []string{"br-*-def"}, true},
		{"middle wildcard no match", "br-abc-xyz", []string{"br-*-def"}, false},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := excludedInterface(tc.iface, tc.patterns)
			if got != tc.want {
				t.Errorf("excludedInterface(%q, %v) = %v, want %v", tc.iface, tc.patterns, got, tc.want)
			}
		})
	}
}

func TestSocketBuffersAreEnlarged(t *testing.T) {
	c, err := listenUDP("udp4", 0)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	plain, err := net.ListenUDP("udp4", nil)
	if err != nil {
		t.Fatal(err)
	}
	defer plain.Close()
	got, def := receiveBuffer(t, c), receiveBuffer(t, plain)
	t.Logf("receive buffer %d bytes, system default %d", got, def)
	// Linux without CAP_NET_ADMIN stops at net.core.rmem_max, which may be
	// the default.
	if got < def || (runtime.GOOS == "windows" && got < socketBufferSize) {
		t.Fatalf("receive buffer is %d bytes, system default %d", got, def)
	}
}

// With the relay down, a peer that has no trusted direct path is still sent
// to over the path that answered last: after idling, and during a ban.
func TestRelayDownUsesLastWorkingPath(t *testing.T) {
	const wgResponsePacket = "\x02\x00\x00\x00response-to-a-handshake"
	for _, tc := range []struct {
		name string
		derp string
		ban  bool
	}{
		{"idle", "ws://127.0.0.1:1/derp", false},
		{"banned", "ws://127.0.0.1:1/derp", true},
		{"no relay configured", "", false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate(), HomeDERP: tc.derp})
			t.Cleanup(b.Shutdown)
			if _, _, err := b.Open(0); err != nil {
				t.Fatal(err)
			}
			tp := newTestPeer(t, b)
			now := time.Now()
			b.mu.Lock()
			p := b.peers[tp.node.Public()]
			p.addCandidate(netip.MustParseAddrPort("127.0.0.1:9"), now)
			p.addCandidate(netip.MustParseAddrPort("127.0.0.1:10"), now).lastPong = now.Add(-time.Hour)
			p.addCandidate(netip.MustParseAddrPort(tp.conn.LocalAddr().String()), now).lastPong = now.Add(-2 * TrustWindow)
			if tc.ban {
				p.directBanUntil = now.Add(DirectBanDuration)
			}
			b.mu.Unlock()

			if err := b.sendToPeer(tp.node.Public(), [][]byte{[]byte(wgResponsePacket)}); err != nil {
				t.Fatal(err)
			}
			buf := make([]byte, 2048)
			tp.conn.SetReadDeadline(time.Now().Add(2 * time.Second))
			for {
				n, err := tp.conn.Read(buf)
				if err != nil {
					t.Fatalf("the packet did not arrive over the last working path: %v", err)
				}
				if string(buf[:n]) == wgResponsePacket {
					return
				}
			}
		})
	}
}
