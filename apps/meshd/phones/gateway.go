package phones

import (
	"bufio"
	"fmt"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"golang.zx2c4.com/wireguard/conn"
	"golang.zx2c4.com/wireguard/device"

	"uzek.local/derp/key"
	"uzek.local/meshd/engine"
)

// gateway is the WireGuard device the phones connect to: plain WireGuard on
// its own UDP port with its own key, so that a phone's configuration stays
// valid when mesh node keys rotate. It hands each phone's packets to that
// phone's mesh engine and back.
type gateway struct {
	dev *device.Device
	tun *pipe

	mu     sync.RWMutex
	byAddr map[netip.Addr]*link
}

// link joins one phone to its mesh engine.
type link struct {
	pub   key.Public
	addrs []netip.Addr
	mesh  *pipe // the engine's TUN; nil until the engine starts
}

func newGateway(priv key.Private, port uint16, logf func(string, ...any)) (*gateway, error) {
	g := &gateway{byAddr: make(map[netip.Addr]*link)}
	g.tun = newPipe("telefon", engine.DefaultMTU, g.fromPhone)
	g.dev = device.NewDevice(g.tun, conn.NewDefaultBind(), &device.Logger{
		Verbosef: func(string, ...any) {},
		Errorf: func(f string, a ...any) {
			msg := fmt.Sprintf(f, a...)
			if strings.Contains(msg, "no known endpoint") {
				return // a peer sent to a phone whose app is off
			}
			logf("phones: wireguard: %s", msg)
		},
	})
	if err := g.dev.IpcSet(fmt.Sprintf("private_key=%s\nlisten_port=%d\n", priv.Hex(), port)); err != nil {
		g.dev.Close()
		return nil, fmt.Errorf("phones: configuring WireGuard: %w", err)
	}
	if err := g.dev.Up(); err != nil {
		g.dev.Close()
		return nil, fmt.Errorf("phones: opening UDP port %d: %w", port, err)
	}
	return g, nil
}

func (g *gateway) close() { g.dev.Close() }

// add lets a phone in. WireGuard then accepts packets from it only with
// these source addresses, and sends packets for them only to it.
func (g *gateway) add(pub key.Public, as []netip.Addr) (*link, error) {
	var sb strings.Builder
	fmt.Fprintf(&sb, "public_key=%s\nreplace_allowed_ips=true\n", pub.Hex())
	for _, a := range as {
		fmt.Fprintf(&sb, "allowed_ip=%s\n", netip.PrefixFrom(a, a.BitLen()))
	}
	l := &link{pub: pub, addrs: as}
	g.mu.Lock()
	for _, a := range as {
		if g.byAddr[a] != nil {
			g.mu.Unlock()
			return nil, fmt.Errorf("phones: %s already belongs to another phone", a)
		}
	}
	for _, a := range as {
		g.byAddr[a] = l
	}
	g.mu.Unlock()
	if err := g.dev.IpcSet(sb.String()); err != nil {
		g.forget(l)
		return nil, fmt.Errorf("phones: adding the phone: %w", err)
	}
	return l, nil
}

func (g *gateway) forget(l *link) {
	g.mu.Lock()
	defer g.mu.Unlock()
	for _, a := range l.addrs {
		delete(g.byAddr, a)
	}
}

func (g *gateway) remove(l *link) error {
	g.forget(l)
	// Not under g.mu: WireGuard waits for the peer's receiver, which may be
	// in fromPhone.
	return g.dev.IpcSet(fmt.Sprintf("public_key=%s\nremove=true\n", l.pub.Hex()))
}

// meshTUN returns the TUN device for the phone's mesh engine and connects
// the two. An engine that starts again gets a new one.
func (g *gateway) meshTUN(l *link) *pipe {
	p := newPipe("telefon-mesh", engine.DefaultMTU, func(pkt []byte) {
		// From a mesh peer, already through this phone's packet filter. The
		// peer chose the destination: without this check it could reach
		// another phone past that phone's filter.
		_, dst, ok := addrs(pkt)
		if !ok {
			return
		}
		if slices.Contains(l.addrs, dst) {
			g.tun.send(pkt)
		}
	})
	g.mu.Lock()
	l.mesh = p
	g.mu.Unlock()
	return p
}

// fromPhone takes a decrypted packet to the phone's own engine, which routes
// it to a mesh peer. Anything that is not for a peer is dropped there.
func (g *gateway) fromPhone(pkt []byte) {
	src, _, ok := addrs(pkt)
	if !ok {
		return
	}
	g.mu.RLock()
	defer g.mu.RUnlock()
	if l := g.byAddr[src]; l != nil && l.mesh != nil {
		l.mesh.send(pkt)
	}
}

// peerStats is what WireGuard knows about a phone.
type peerStats struct {
	lastHandshake time.Time
	endpoint      string
	rx, tx        uint64
}

func (g *gateway) stats() map[string]peerStats {
	out := make(map[string]peerStats)
	text, err := g.dev.IpcGet()
	if err != nil {
		return out
	}
	var cur string
	sc := bufio.NewScanner(strings.NewReader(text))
	for sc.Scan() {
		k, v, _ := strings.Cut(sc.Text(), "=")
		if k == "public_key" {
			cur = v
			out[cur] = peerStats{}
			continue
		}
		s, ok := out[cur]
		if !ok {
			continue
		}
		switch k {
		case "endpoint":
			s.endpoint = v
		case "last_handshake_time_sec":
			if sec, _ := strconv.ParseInt(v, 10, 64); sec > 0 {
				s.lastHandshake = time.Unix(sec, 0)
			}
		case "rx_bytes":
			s.rx, _ = strconv.ParseUint(v, 10, 64)
		case "tx_bytes":
			s.tx, _ = strconv.ParseUint(v, 10, 64)
		}
		out[cur] = s
	}
	return out
}
