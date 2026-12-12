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

// The macOS router runs ifconfig and route. Not yet tried on a Mac.
type darwinRouter struct {
	name string
	logf func(string, ...any)

	mu     sync.Mutex
	addrs  []netip.Prefix
	routes []netip.Prefix
	noV6   bool // IPv6 is off on this system
}

func open(opts Options) (tun.Device, Router, error) {
	dev, err := tun.CreateTUN("utun", opts.MTU)
	if err != nil {
		return nil, nil, fmt.Errorf("ostun: creating utun: %w", err)
	}
	name, err := dev.Name()
	if err != nil {
		dev.Close()
		return nil, nil, err
	}
	if err := run("ifconfig", name, "mtu", strconv.Itoa(opts.MTU), "up"); err != nil {
		dev.Close()
		return nil, nil, err
	}
	return dev, &darwinRouter{name: name, logf: opts.Logf}, nil
}

func (r *darwinRouter) Set(addrs, routes []netip.Prefix) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	addrs, routes = hostPrefixes(addrs), normalize(routes)
	if r.noV6 {
		addrs, routes = only4(addrs), only4(routes)
	}

	add, del := diff(r.addrs, addrs)
	for _, p := range del {
		if err := run("ifconfig", r.name, family(p), p.Addr().String(), "-alias"); err != nil {
			r.logf("ostun: %v", err)
		}
	}
	for _, p := range add {
		var err error
		if p.Addr().Is4() {
			a := p.Addr().String()
			err = run("ifconfig", r.name, "inet", a, a, "netmask", "255.255.255.255", "alias")
		} else {
			err = run("ifconfig", r.name, "inet6", p.Addr().String(), "prefixlen", "128", "alias")
		}
		if err != nil {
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
		if err := run("route", "-q", "-n", "delete", "-"+family(p), p.String(), "-interface", r.name); err != nil {
			r.logf("ostun: %v", err)
		}
	}
	var firstErr error
	kept := without(routes, add)
	for _, p := range add {
		if err := run("route", "-q", "-n", "add", "-"+family(p), p.String(), "-interface", r.name); err != nil {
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

func (r *darwinRouter) Close() error { return nil }

func family(p netip.Prefix) string {
	if p.Addr().Is4() {
		return "inet"
	}
	return "inet6"
}

func run(name string, args ...string) error {
	out, err := exec.Command(name, args...).CombinedOutput()
	if err != nil {
		return fmt.Errorf("ostun: %s %s: %v: %s", name, strings.Join(args, " "), err, strings.TrimSpace(string(out)))
	}
	return nil
}
