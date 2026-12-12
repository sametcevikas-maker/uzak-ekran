package magicbind

import (
	"net/netip"
	"testing"
	"time"

	"uzek.local/derp/key"
)

func TestChooseBestPrefersLowLatencyWithHysteresis(t *testing.T) {
	p := newPeer(key.NewPrivate().Public(), nil)
	now := time.Now()
	lan := netip.MustParseAddrPort("192.168.1.5:41641")
	wan := netip.MustParseAddrPort("203.0.113.5:41641")

	p.addCandidate(wan, time.Time{}).lastPong = now
	p.candidates[wan].latency = 30 * time.Millisecond
	p.chooseBest(now)
	if p.best != wan {
		t.Fatalf("best = %v, want %v", p.best, wan)
	}

	// Slightly faster (under 20%): keep the current path.
	c := p.addCandidate(lan, time.Time{})
	c.lastPong, c.latency = now, 26*time.Millisecond
	p.chooseBest(now)
	if p.best != wan {
		t.Fatalf("switched for a small gain: best = %v", p.best)
	}

	// Clearly faster: switch.
	c.latency = time.Millisecond
	p.chooseBest(now)
	if p.best != lan {
		t.Fatalf("best = %v, want %v", p.best, lan)
	}

	// Untrusted after the trust window.
	if _, ok := p.directAddr(now.Add(TrustWindow + time.Millisecond)); ok {
		t.Fatal("path still trusted after the trust window")
	}
}

func TestCandidateLimit(t *testing.T) {
	p := newPeer(key.NewPrivate().Public(), nil)
	now := time.Now()
	cfg := netip.MustParseAddrPort("198.51.100.1:1")
	p.setConfigEndpoints([]netip.AddrPort{cfg})
	for i := 0; i < 3*maxCandidates; i++ {
		ap := netip.AddrPortFrom(netip.AddrFrom4([4]byte{10, 0, byte(i >> 8), byte(i)}), 41641)
		p.addCandidate(ap, now.Add(time.Duration(i)*time.Millisecond))
	}
	if len(p.candidates) > maxCandidates {
		t.Fatalf("%d candidates, limit %d", len(p.candidates), maxCandidates)
	}
	if p.candidates[cfg] == nil {
		t.Fatal("configured endpoint was evicted")
	}
}

func TestUsableRemoteSkipsExcludedRanges(t *testing.T) {
	b := New(Options{
		PrivateKey: key.NewPrivate(),
		DiscoKey:   key.NewPrivate(),
		ExcludePrefixes: []netip.Prefix{
			netip.MustParsePrefix("100.64.0.0/10"),
			netip.MustParsePrefix("fd7a:115c:a1e0::/48"),
		},
	})
	defer b.Shutdown()
	for s, want := range map[string]bool{
		"94.235.129.27:16830":               true,
		"[2a02:ff0:1405:e408::9]:57590":     true,
		"192.168.1.160:57590":               true,
		"127.0.0.1:41641":                   true,
		"[fd7a:115c:a1e0::e12c:cf3f]:57590": false, // Tailscale's tunnel
		"100.79.207.62:41641":               false, // CGNAT / mesh range
		"[fe80::1]:41641":                   false,
		"224.0.0.1:41641":                   false,
		"94.235.129.27:0":                   false,
	} {
		if got := b.usableRemote(netip.MustParseAddrPort(s)); got != want {
			t.Errorf("usableRemote(%s) = %v, want %v", s, got, want)
		}
	}
}

func TestNetworkChangeKeepsWorkingDirectPath(t *testing.T) {
	b := New(Options{PrivateKey: key.NewPrivate(), DiscoKey: key.NewPrivate()})
	defer b.Shutdown()
	k := key.NewPrivate().Public()
	p := newPeer(k, nil)
	now := time.Now()
	lan := netip.MustParseAddrPort("192.168.1.160:41641")
	c := p.addCandidate(lan, time.Time{})
	c.lastPong, c.latency = now, 4*time.Millisecond
	p.chooseBest(now)
	b.mu.Lock()
	b.peers[k] = p
	b.mu.Unlock()

	b.onNetworkChange()

	if addr, ok := p.directAddr(now); !ok || addr != lan {
		t.Fatalf("direct path dropped on a network change: %v %v", addr, ok)
	}
	// It is still dropped when it stops answering.
	if _, ok := p.directAddr(now.Add(TrustWindow + time.Millisecond)); ok {
		t.Fatal("unanswered path still trusted after the trust window")
	}
}
