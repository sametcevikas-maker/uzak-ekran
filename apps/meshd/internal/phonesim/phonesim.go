// Package phonesim is a stand-in for the WireGuard app on a phone, for
// tests: it runs a wg-quick configuration with plain wireguard-go on a
// network stack of its own (no TUN device, no administrator rights).
package phonesim

import (
	"encoding/base64"
	"encoding/hex"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"strconv"
	"strings"
	"time"

	"golang.org/x/net/icmp"
	"golang.org/x/net/ipv4"
	"golang.zx2c4.com/wireguard/conn"
	"golang.zx2c4.com/wireguard/device"
	"golang.zx2c4.com/wireguard/tun/netstack"
)

// Phone is a running stand-in.
type Phone struct {
	Net  *netstack.Net
	Addr netip.Addr // its first address
	dev  *device.Device
}

// Start runs conf. endpoint, when not empty, replaces the configured one.
func Start(conf, endpoint string) (*Phone, error) {
	var addrs []netip.Addr
	var iface, peer strings.Builder
	mtu := 1420
	hexKey := func(v string) string {
		b, _ := base64.StdEncoding.DecodeString(v)
		return hex.EncodeToString(b)
	}
	for _, line := range strings.Split(conf, "\n") {
		k, v, ok := strings.Cut(line, "=")
		if !ok {
			continue
		}
		k, v = strings.TrimSpace(k), strings.TrimSpace(v)
		switch k {
		case "PrivateKey":
			fmt.Fprintf(&iface, "private_key=%s\n", hexKey(v))
		case "Address":
			for _, s := range strings.Split(v, ",") {
				p, err := netip.ParsePrefix(strings.TrimSpace(s))
				if err != nil {
					return nil, err
				}
				addrs = append(addrs, p.Addr())
			}
		case "MTU":
			mtu, _ = strconv.Atoi(v)
		case "PublicKey":
			fmt.Fprintf(&peer, "public_key=%s\n", hexKey(v))
		case "AllowedIPs":
			for _, s := range strings.Split(v, ",") {
				fmt.Fprintf(&peer, "allowed_ip=%s\n", strings.TrimSpace(s))
			}
		case "Endpoint":
			if endpoint != "" {
				v = endpoint
			}
			ua, err := net.ResolveUDPAddr("udp", v)
			if err != nil {
				return nil, err
			}
			ap := ua.AddrPort()
			fmt.Fprintf(&peer, "endpoint=%s\n", netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port()))
		default:
			return nil, fmt.Errorf("phonesim: unknown setting %q", k)
		}
	}
	if len(addrs) == 0 {
		return nil, fmt.Errorf("phonesim: no address")
	}
	tdev, tnet, err := netstack.CreateNetTUN(addrs, nil, mtu)
	if err != nil {
		return nil, err
	}
	dev := device.NewDevice(tdev, conn.NewDefaultBind(), device.NewLogger(device.LogLevelError, "phonesim: "))
	if err := dev.IpcSet(iface.String() + peer.String()); err != nil {
		dev.Close()
		return nil, err
	}
	if err := dev.Up(); err != nil {
		dev.Close()
		return nil, err
	}
	return &Phone{Net: tnet, Addr: addrs[0], dev: dev}, nil
}

// Close disconnects the phone.
func (p *Phone) Close() { p.dev.Close() }

// Ping sends echo requests to an IPv4 address until one is answered or
// timeout passes.
func (p *Phone) Ping(ip netip.Addr, timeout time.Duration) (time.Duration, error) {
	deadline := time.Now().Add(timeout)
	for time.Now().Before(deadline) {
		if rtt, err := p.pingOnce(ip); err == nil {
			return rtt, nil
		} else if !errors.Is(err, os.ErrDeadlineExceeded) {
			return 0, err
		}
	}
	return 0, fmt.Errorf("no answer from %s within %v", ip, timeout)
}

// pingOnce sends one echo request and waits up to 500 ms for its answer. Each
// request has its own connection: netstack announces a packet only when the
// connection's buffer was empty, so two late answers to earlier requests would
// make every later read on a shared connection time out.
func (p *Phone) pingOnce(ip netip.Addr) (time.Duration, error) {
	c, err := p.Net.Dial("ping4", ip.String())
	if err != nil {
		return 0, err
	}
	defer c.Close()
	msg, err := (&icmp.Message{Type: ipv4.ICMPTypeEcho, Body: &icmp.Echo{Seq: 1, Data: []byte("telefon")}}).Marshal(nil)
	if err != nil {
		return 0, err
	}
	start := time.Now()
	if _, err := c.Write(msg); err != nil {
		return 0, err
	}
	_ = c.SetReadDeadline(start.Add(500 * time.Millisecond))
	if _, err := c.Read(make([]byte, 1500)); err != nil {
		return 0, err
	}
	return time.Since(start), nil
}
