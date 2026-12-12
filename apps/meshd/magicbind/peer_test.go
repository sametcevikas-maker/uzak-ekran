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
