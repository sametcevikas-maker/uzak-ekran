package phones

import (
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"
	"time"

	"golang.zx2c4.com/wireguard/tun/netstack"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/filter"
	"uzek.local/meshd/internal/phonesim"
)

var (
	pcAddr = netip.MustParseAddr("100.64.0.1")
	aAddr  = netip.MustParseAddr("100.64.0.2")
	bAddr  = netip.MustParseAddr("100.64.0.3")
)

func freeUDPPort(t *testing.T) uint16 {
	t.Helper()
	c, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	return uint16(c.LocalAddr().(*net.UDPAddr).Port)
}

// lab is a gateway with two phones, a and b, and one computer.
type lab struct {
	gw     *gateway
	links  map[netip.Addr]*link
	eng    map[netip.Addr]*engine.Engine
	filter map[netip.Addr]*filter.Filter
	phone  map[netip.Addr]*phonesim.Phone
	pcNet  *netstack.Net
	conf   map[netip.Addr]string
}

func newLab(t *testing.T) *lab {
	t.Helper()
	s := derpserver.NewServer(derpserver.Config{})
	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, s)
	hs := httptest.NewServer(mux)
	t.Cleanup(hs.Close)

	l := &lab{links: map[netip.Addr]*link{}, eng: map[netip.Addr]*engine.Engine{}, filter: map[netip.Addr]*filter.Filter{}, phone: map[netip.Addr]*phonesim.Phone{}, conf: map[netip.Addr]string{}}
	config := func(a netip.Addr) engine.Config {
		f := filter.New()
		f.SetRules([]filter.Rule{{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}}})
		l.filter[a] = f
		return engine.Config{
			PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate(),
			Addresses: []netip.Prefix{netip.PrefixFrom(a, 32)}, HomeDERP: hs.URL + derpproto.Path,
			IncludeLoopback: true, Filter: f, Logf: t.Logf,
		}
	}
	gwKey, port := key.NewPrivate(), freeUDPPort(t)
	var err error
	if l.gw, err = newGateway(gwKey, port, t.Logf); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(l.gw.close)
	pc, pcNet, err := engine.NewNetstack(config(pcAddr))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { pc.Close() })
	l.eng[pcAddr], l.pcNet = pc, pcNet
	for _, a := range []netip.Addr{aAddr, bAddr} {
		priv := key.NewPrivate()
		if l.links[a], err = l.gw.add(priv.Public(), []netip.Addr{a}); err != nil {
			t.Fatal(err)
		}
		e, err := engine.New(config(a), l.gw.meshTUN(l.links[a]))
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { e.Close() })
		l.eng[a] = e
		conf := wireguardConfig(record{Addresses: []netip.Prefix{netip.PrefixFrom(a, 32)}}, priv, gwKey.Public(), fmt.Sprintf("127.0.0.1:%d", port))
		l.conf[a] = conf
		p, err := phonesim.Start(conf, "")
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(p.Close)
		l.phone[a] = p
	}
	l.connect(t, nil)
	return l
}

// connect makes every node a peer of every other one. extra adds allowed
// addresses of a peer as the computer sees it.
func (l *lab) connect(t *testing.T, extra map[netip.Addr][]netip.Prefix) {
	t.Helper()
	for self, e := range l.eng {
		var peers []engine.Peer
		for a, o := range l.eng {
			if a == self {
				continue
			}
			p := engine.Peer{NodeKey: o.NodeKey(), DiscoKey: o.DiscoKey(), AllowedIPs: []netip.Prefix{netip.PrefixFrom(a, 32)}}
			if self == pcAddr {
				p.AllowedIPs = append(p.AllowedIPs, extra[a]...)
			}
			peers = append(peers, p)
		}
		if err := e.SetPeers(peers); err != nil {
			t.Fatal(err)
		}
	}
}

// pcPing checks that the computer reaches the echo service at ip.
func (l *lab) pcPing(ip netip.Addr, timeout time.Duration) error {
	c, err := l.pcNet.DialUDPAddrPort(netip.AddrPort{}, netip.AddrPortFrom(ip, 7))
	if err != nil {
		return err
	}
	defer c.Close()
	buf := make([]byte, 16)
	for end := time.Now().Add(timeout); time.Now().Before(end); {
		if _, err := c.Write([]byte("merhaba")); err != nil {
			return err
		}
		_ = c.SetReadDeadline(time.Now().Add(300 * time.Millisecond))
		if n, err := c.Read(buf); err == nil && string(buf[:n]) == "merhaba" {
			return nil
		}
	}
	return fmt.Errorf("no answer from %s", ip)
}

// echo answers UDP port 7 on the phone.
func echo(t *testing.T, p *phonesim.Phone) {
	t.Helper()
	pc, err := p.Net.ListenUDPAddrPort(netip.AddrPortFrom(p.Addr, 7))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { pc.Close() })
	go func() {
		buf := make([]byte, 1500)
		for {
			n, a, err := pc.ReadFrom(buf)
			if err != nil {
				return
			}
			_, _ = pc.WriteTo(buf[:n], a)
		}
	}()
}

func TestPhonesThroughGateway(t *testing.T) {
	l := newLab(t)
	echo(t, l.phone[aAddr])
	echo(t, l.phone[bAddr])

	// b connects by itself, as the app does when it is switched on: the
	// gateway cannot reach a phone before.
	if _, err := l.phone[bAddr].Ping(pcAddr, 15*time.Second); err != nil {
		t.Fatalf("phone b -> pc: %v", err)
	}
	for _, dst := range []netip.Addr{pcAddr, bAddr} {
		if rtt, err := l.phone[aAddr].Ping(dst, 15*time.Second); err != nil {
			t.Fatalf("phone a -> %s: %v", dst, err)
		} else {
			t.Logf("phone a -> %s: %v", dst, rtt)
		}
	}
	for _, a := range []netip.Addr{aAddr, bAddr} {
		if err := l.pcPing(a, 10*time.Second); err != nil {
			t.Fatalf("pc -> phone: %v", err)
		}
	}

	// The gateway applies each phone's packet filter for it, and the
	// phone's own connections keep working.
	l.filter[bAddr].SetRules(nil)
	if err := l.pcPing(bAddr, 1500*time.Millisecond); err == nil {
		t.Error("pc reached phone b past its packet filter")
	}
	if _, err := l.phone[bAddr].Ping(pcAddr, 5*time.Second); err != nil {
		t.Errorf("phone b with an empty filter -> pc: %v", err)
	}

	// A peer must not reach phone b through phone a's node.
	l.filter[aAddr].SetRules([]filter.Rule{{Accept: true, Src: []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}}})
	delete(l.eng, bAddr)
	l.connect(t, map[netip.Addr][]netip.Prefix{aAddr: {netip.PrefixFrom(bAddr, 32)}})
	before := l.gw.stats()[l.links[bAddr].pub.Hex()].tx
	if err := l.pcPing(bAddr, 1500*time.Millisecond); err == nil {
		t.Error("pc reached phone b through phone a's node")
	}
	if after := l.gw.stats()[l.links[bAddr].pub.Hex()].tx; after != before {
		t.Errorf("phone b was sent %d bytes through phone a's node", after-before)
	}

	// Removing a phone cuts it off at once.
	if err := l.gw.remove(l.links[aAddr]); err != nil {
		t.Fatal(err)
	}
	if _, err := l.phone[aAddr].Ping(pcAddr, 1500*time.Millisecond); err == nil {
		t.Error("a removed phone still reaches the mesh")
	}
}

func TestGatewayRefusesTakenAddress(t *testing.T) {
	g, err := newGateway(key.NewPrivate(), freeUDPPort(t), t.Logf)
	if err != nil {
		t.Fatal(err)
	}
	defer g.close()
	first, err := g.add(key.NewPrivate().Public(), []netip.Addr{aAddr})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := g.add(key.NewPrivate().Public(), []netip.Addr{aAddr}); err == nil {
		t.Fatal("two phones got the same address")
	}
	if g.byAddr[aAddr] != first {
		t.Fatal("the first phone lost its address")
	}
}

func TestWireguardConfig(t *testing.T) {
	priv, gw := key.NewPrivate(), key.NewPrivate().Public()
	conf := wireguardConfig(record{Addresses: []netip.Prefix{netip.MustParsePrefix("100.64.0.7/32"), netip.MustParsePrefix("fd7a:7a6b:6d73::6440:7/128")}}, priv, gw, "ev.example.com:51820")
	for _, want := range []string{
		"PrivateKey = " + priv.String(), "Address = 100.64.0.7/32, fd7a:7a6b:6d73::6440:7/128", "MTU = 1280",
		"PublicKey = " + gw.String(), "AllowedIPs = 100.64.0.0/10, fd7a:7a6b:6d73::/48\n", "Endpoint = ev.example.com:51820",
	} {
		if !strings.Contains(conf, want) {
			t.Errorf("missing %q in:\n%s", want, conf)
		}
	}
	conf = wireguardConfig(record{Addresses: []netip.Prefix{netip.MustParsePrefix("10.77.1.2/32")}}, priv, gw, "x:1")
	if !strings.Contains(conf, ", 10.77.0.0/16\n") {
		t.Errorf("a mesh range of the control plane's own is not routed:\n%s", conf)
	}
}

func TestParseEndpoint(t *testing.T) {
	for in, want := range map[string]string{
		"ev.example.com": "ev.example.com 0", "ev.example.com:443": "ev.example.com 443",
		"203.0.113.7": "203.0.113.7 0", "[2001:db8::1]:51820": "2001:db8::1 51820", "2001:db8::1": "2001:db8::1 0",
		"": "", "127.0.0.1": "", "0.0.0.0:5": "", "ev:0": "", "ev:99999": "", "bir ad": "", "a\nb": "",
	} {
		h, p, err := parseEndpoint(in)
		got := ""
		if err == nil {
			got = fmt.Sprintf("%s %d", h, p)
		}
		if got != want {
			t.Errorf("parseEndpoint(%q) = %q (%v), want %q", in, got, err, want)
		}
	}
}

// A phone that starts over (app closed, another network) comes back from a
// new port with a new session.
func TestPhoneComesBack(t *testing.T) {
	l := newLab(t)
	for i := range 3 {
		if _, err := l.phone[aAddr].Ping(pcAddr, 12*time.Second); err != nil {
			t.Fatalf("connection %d: %v", i, err)
		}
		l.phone[aAddr].Close()
		// WireGuard refuses a handshake whose time stamp (steps of 17 ms)
		// is not newer than the last one.
		time.Sleep(40 * time.Millisecond)
		p, err := phonesim.Start(l.conf[aAddr], "")
		if err != nil {
			t.Fatal(err)
		}
		l.phone[aAddr] = p
	}
}
