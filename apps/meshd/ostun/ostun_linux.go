package ostun

import (
	"fmt"
	"net/netip"
	"os/exec"
	"strconv"
	"strings"
	"sync"

	"golang.zx2c4.com/wireguard/tun"
)

// The Linux router runs iproute2's ip, like wg-quick.
type linuxRouter struct {
	name string
	logf func(string, ...any)

	mu     sync.Mutex
	addrs  []netip.Prefix
	routes []netip.Prefix
	noV6   bool // IPv6 is off on this system
}

func open(opts Options) (tun.Device, Router, error) {
	if _, err := exec.LookPath("ip"); err != nil {
		return nil, nil, fmt.Errorf("ostun: iproute2 (ip) is needed: %w", err)
	}
	dev, err := tun.CreateTUN(opts.Name, opts.MTU)
	if err != nil {
		return nil, nil, fmt.Errorf("ostun: creating %s: %w", opts.Name, err)
	}
	name, err := dev.Name()
	if err != nil {
		dev.Close()
		return nil, nil, err
	}
	r := &linuxRouter{name: name, logf: opts.Logf}
	if err := ip("link", "set", "dev", name, "mtu", strconv.Itoa(opts.MTU), "up"); err != nil {
		dev.Close()
		return nil, nil, err
	}
	return dev, r, nil
}

func (r *linuxRouter) Set(addrs, routes []netip.Prefix) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	addrs, routes = hostPrefixes(addrs), normalize(routes)
	if r.noV6 {
		addrs, routes = only4(addrs), only4(routes)
	}

	add, del := diff(r.addrs, addrs)
	for _, p := range del {
		if err := ip("addr", "del", p.String(), "dev", r.name); err != nil {
			r.logf("ostun: %v", err)
		}
	}
	for _, p := range add {
		if err := ip("addr", "replace", p.String(), "dev", r.name); err != nil {
			if p.Addr().Is6() {
				r.noV6 = true
				r.logf("ostun: IPv6 is not available on %s (%v); mesh IPv6 addresses are not used", r.name, err)
				addrs, routes = only4(addrs), only4(routes)
				break
			}
			return err
		}
	}
	r.addrs = addrs

	add, del = diff(r.routes, routes)
	for _, p := range del {
		if err := ip("route", "del", p.String(), "dev", r.name); err != nil {
			r.logf("ostun: %v", err)
		}
	}
	var firstErr error
	kept := without(routes, add)
	for _, p := range add {
		if err := ip("route", "replace", p.String(), "dev", r.name); err != nil {
			if firstErr == nil {
				firstErr = err
			}
			continue
		}
		kept = append(kept, p)
	}
	r.routes = normalize(kept)
	return firstErr
}

// Close does nothing: the kernel drops the addresses and routes with the
// device.
func (r *linuxRouter) Close() error { return nil }

func ip(args ...string) error {
	out, err := exec.Command("ip", args...).CombinedOutput()
	if err != nil {
		return fmt.Errorf("ostun: ip %s: %v: %s", strings.Join(args, " "), err, strings.TrimSpace(string(out)))
	}
	return nil
}
