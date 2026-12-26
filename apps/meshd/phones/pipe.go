package phones

import (
	"net/netip"
	"os"
	"sync"
	"sync/atomic"

	"golang.zx2c4.com/wireguard/tun"
)

// pipeQueue is how many packets wait for WireGuard to read them. When it is
// full packets are dropped, as a slow link would, so one phone cannot stall
// another.
const pipeQueue = 1024

// pipe is a tun.Device whose system side is this process: packets given to
// send are what WireGuard reads (and encrypts), packets WireGuard decrypts
// go to out.
type pipe struct {
	name    string
	mtu     int
	out     func(pkt []byte) // must not keep pkt
	queue   chan []byte
	events  chan tun.Event
	closed  chan struct{}
	once    sync.Once
	dropped atomic.Uint64
}

var _ tun.Device = (*pipe)(nil)

func newPipe(name string, mtu int, out func([]byte)) *pipe {
	return &pipe{name: name, mtu: mtu, out: out, queue: make(chan []byte, pipeQueue), events: make(chan tun.Event), closed: make(chan struct{})}
}

// send queues a copy of pkt for WireGuard.
func (p *pipe) send(pkt []byte) {
	select {
	case <-p.closed:
		return
	default:
	}
	select {
	case p.queue <- append([]byte(nil), pkt...):
	default:
		p.dropped.Add(1)
	}
}

func (p *pipe) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	n := 0
	put := func(pkt []byte) {
		if len(bufs[n])-offset >= len(pkt) {
			sizes[n] = copy(bufs[n][offset:], pkt)
			n++
		}
	}
	for n == 0 {
		select {
		case <-p.closed:
			return 0, os.ErrClosed
		case pkt := <-p.queue:
			put(pkt)
		}
	}
	for n < len(bufs) {
		select {
		case pkt := <-p.queue:
			put(pkt)
		default:
			return n, nil
		}
	}
	return n, nil
}

func (p *pipe) Write(bufs [][]byte, offset int) (int, error) {
	select {
	case <-p.closed:
		return 0, os.ErrClosed
	default:
	}
	for _, b := range bufs {
		p.out(b[offset:])
	}
	return len(bufs), nil
}

func (p *pipe) File() *os.File           { return nil }
func (p *pipe) MTU() (int, error)        { return p.mtu, nil }
func (p *pipe) Name() (string, error)    { return p.name, nil }
func (p *pipe) Events() <-chan tun.Event { return p.events }
func (p *pipe) BatchSize() int           { return 1 }

func (p *pipe) Close() error {
	p.once.Do(func() {
		close(p.closed)
		close(p.events)
	})
	return nil
}

// addrs returns an IP packet's source and destination address.
func addrs(pkt []byte) (src, dst netip.Addr, ok bool) {
	if len(pkt) < 1 {
		return
	}
	switch pkt[0] >> 4 {
	case 4:
		if len(pkt) < 20 {
			return
		}
		return netip.AddrFrom4([4]byte(pkt[12:16])), netip.AddrFrom4([4]byte(pkt[16:20])), true
	case 6:
		if len(pkt) < 40 {
			return
		}
		return netip.AddrFrom16([16]byte(pkt[8:24])), netip.AddrFrom16([16]byte(pkt[24:40])), true
	}
	return
}
