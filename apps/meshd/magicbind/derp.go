package magicbind

import (
	"context"
	"net/netip"
	"slices"
	"sync"
	"sync/atomic"
	"time"

	"uzek.local/derp/derpclient"
	"uzek.local/derp/key"
	"uzek.local/meshd/disco"
)

const (
	derpSendQueue      = 1024
	derpKeepalive      = 20 * time.Second
	derpPongTimeout    = 10 * time.Second
	derpIdleClose      = 60 * time.Second
	derpMaxBackoff     = 10 * time.Second
	derpDialTimeout    = 10 * time.Second
	derpPeerGoneLogGap = 30 * time.Second
	derpMinBackoff     = 100 * time.Millisecond
	// derpProbeTimeout is how long a connection has to answer a Ping sent
	// because the network changed under it.
	derpProbeTimeout = 2 * time.Second
)

// derpConn keeps one connection to a DERP server up, reconnecting with
// backoff. Packets queued while disconnected are dropped when the queue is
// full, as a congested UDP path would drop them.
type derpConn struct {
	b    *Bind
	url  string
	home bool

	sendCh chan derpOut
	stop   chan struct{}
	once   sync.Once
	// netChange carries the machine's addresses after they changed.
	netChange chan []netip.Addr

	mu          sync.Mutex
	connected   bool
	lastUsed    time.Time
	lastErr     error
	connectedAt time.Time
	peerGoneLog map[key.Public]time.Time
}

type derpOut struct {
	dst key.Public
	pkt []byte
}

// derpConnLocked returns the connection for url, starting it if needed.
// b.mu must be held.
func (b *Bind) derpConnLocked(url string) *derpConn {
	if url == "" {
		return nil
	}
	d := b.derps[url]
	if d == nil {
		select {
		case <-b.shutdown:
			return nil
		default:
		}
		d = &derpConn{
			b:           b,
			url:         url,
			home:        url == b.opts.HomeDERP,
			sendCh:      make(chan derpOut, derpSendQueue),
			stop:        make(chan struct{}),
			netChange:   make(chan []netip.Addr, 1),
			lastUsed:    time.Now(),
			peerGoneLog: make(map[key.Public]time.Time),
		}
		b.derps[url] = d
		b.wg.Add(1)
		go d.run()
	}
	return d
}

func (b *Bind) sendDERPTo(k key.Public, pkt []byte) {
	b.mu.Lock()
	var url string
	if p := b.peers[k]; p != nil {
		url = p.derpURL(b.opts.HomeDERP)
	} else {
		url = b.opts.HomeDERP
	}
	d := b.derpConnLocked(url)
	b.mu.Unlock()
	if d != nil {
		d.send(k, pkt)
	}
}

// closeIdleDERPs closes connections to non-home DERP servers that have not
// been used for a while.
func (b *Bind) closeIdleDERPs(now time.Time) {
	b.mu.Lock()
	defer b.mu.Unlock()
	for url, d := range b.derps {
		if d.home {
			continue
		}
		d.mu.Lock()
		idle := now.Sub(d.lastUsed) > derpIdleClose
		d.mu.Unlock()
		if idle {
			d.close()
			delete(b.derps, url)
		}
	}
}

func (d *derpConn) send(dst key.Public, pkt []byte) {
	d.mu.Lock()
	d.lastUsed = time.Now()
	d.mu.Unlock()
	cp := make([]byte, len(pkt))
	copy(cp, pkt)
	select {
	case d.sendCh <- derpOut{dst, cp}:
	default:
	}
}

func (d *derpConn) close() {
	d.once.Do(func() { close(d.stop) })
}

func (d *derpConn) isConnected() bool {
	d.mu.Lock()
	defer d.mu.Unlock()
	return d.connected
}

// networkChanged tells the connection which addresses the machine has now.
// A connection made from an address that is gone is dead, but TCP would
// retransmit into the void for minutes before saying so.
func (d *derpConn) networkChanged(addrs []netip.Addr) {
	for {
		select {
		case d.netChange <- addrs:
			return
		default:
		}
		select {
		case <-d.netChange: // replace the older news
		default:
		}
	}
}

func (d *derpConn) run() {
	defer d.b.wg.Done()
	backoff := derpMinBackoff
	for {
		select {
		case <-d.stop:
			return
		default:
		}
		c, moved, err := d.dial()
		if err != nil {
			if moved {
				backoff = derpMinBackoff
				continue
			}
			d.mu.Lock()
			first := d.lastErr == nil || d.lastErr.Error() != err.Error()
			d.lastErr = err
			d.mu.Unlock()
			if first {
				d.b.logf("magicbind: DERP %s: %v", d.url, err)
			}
			select {
			case <-d.stop:
				return
			case <-time.After(backoff):
				backoff = min(backoff*2, derpMaxBackoff)
			case <-d.netChange:
				backoff = derpMinBackoff
			}
			continue
		}
		backoff = derpMinBackoff
		d.mu.Lock()
		d.connected, d.lastErr, d.connectedAt = true, nil, time.Now()
		d.mu.Unlock()
		d.b.logf("magicbind: connected to DERP %s", d.url)
		d.serve(c)
		d.mu.Lock()
		d.connected = false
		d.mu.Unlock()
	}
}

// dial makes one connection attempt. moved: the attempt was given up
// because the network changed meanwhile.
func (d *derpConn) dial() (c *derpclient.Client, moved bool, err error) {
	ctx, cancel := context.WithTimeout(context.Background(), derpDialTimeout)
	watch := make(chan bool, 1)
	go func() {
		select {
		case <-d.stop:
			cancel()
		case <-d.netChange:
			cancel()
			watch <- true
			return
		case <-ctx.Done():
		}
		watch <- false
	}()
	c, err = derpclient.Dial(ctx, d.url, d.b.opts.PrivateKey, derpclient.Options{
		TLSConfig: d.b.opts.DERPTLS,
		Token:     d.b.opts.DERPToken,
		ServerKey: d.b.derpServerKey(d.url),
	})
	cancel()
	if moved = <-watch; moved && err == nil {
		// It may have been made from the network we just left.
		c.Abort()
		return nil, true, context.Canceled
	}
	return c, moved, err
}

// serve runs one connection until it fails or the conn is stopped.
func (d *derpConn) serve(c *derpclient.Client) {
	stopped := false
	defer func() {
		if stopped {
			c.Close()
		} else {
			c.Abort()
		}
	}()
	recvErr := make(chan error, 1)
	var pongs atomic.Uint64 // data of the last Pong
	go func() {
		for {
			m, err := c.Recv()
			if err != nil {
				recvErr <- err
				return
			}
			switch m := m.(type) {
			case *derpclient.ReceivedPacket:
				d.b.handleDERPPacket(m.Source, m.Data)
			case *derpclient.PeerGone:
				d.peerGone(m.Key)
			case *derpclient.Pong:
				pongs.Store(m.Data)
			}
		}
	}()

	keepalive := time.NewTicker(derpKeepalive)
	defer keepalive.Stop()
	var pinged uint64 // data of the last Ping
	var deadline <-chan time.Time
	ping := func(timeout time.Duration) error {
		pinged++
		deadline = time.After(timeout)
		return c.Ping(pinged)
	}
	for {
		select {
		case <-d.stop:
			stopped = true
			return
		case err := <-recvErr:
			d.b.logf("magicbind: DERP %s connection lost: %v", d.url, err)
			return
		case out := <-d.sendCh:
			if err := c.Send(out.dst, out.pkt); err != nil {
				d.b.logf("magicbind: DERP %s send failed: %v", d.url, err)
				return
			}
		case addrs := <-d.netChange:
			if la := c.LocalAddr(); la.IsValid() && !slices.Contains(addrs, la) {
				d.b.logf("magicbind: DERP %s: our address %s is gone, reconnecting", d.url, la)
				return
			}
			if err := ping(derpProbeTimeout); err != nil {
				return
			}
		case <-keepalive.C:
			if deadline == nil {
				if err := ping(derpPongTimeout); err != nil {
					return
				}
			}
		case <-deadline:
			deadline = nil
			if pongs.Load() != pinged {
				d.b.logf("magicbind: DERP %s stopped answering, reconnecting", d.url)
				return
			}
		}
	}
}

func (d *derpConn) peerGone(k key.Public) {
	d.mu.Lock()
	last := d.peerGoneLog[k]
	now := time.Now()
	log := now.Sub(last) > derpPeerGoneLogGap
	if log {
		d.peerGoneLog[k] = now
	}
	d.mu.Unlock()
	if log {
		d.b.logf("magicbind: peer %s is not connected to DERP %s", k.ShortString(), d.url)
	}
}

// handleDERPPacket handles a packet relayed from node src.
func (b *Bind) handleDERPPacket(src key.Public, data []byte) {
	if disco.Is(data) {
		b.handleDisco(data, discoSource{viaDERP: true, derpNode: src})
		return
	}
	b.mu.Lock()
	p := b.peers[src]
	b.mu.Unlock()
	if p == nil {
		return
	}
	if wgType(data) == wgTransport {
		if s, ok := b.indexes.Load(wgIndex(data)); ok {
			s.(*wgSession).confirmed.Store(true)
		}
	}
	cp := make([]byte, len(data))
	copy(cp, data)
	select {
	case b.derpRecv <- derpPacket{data: cp, ep: p.derpEP}:
	default:
	}
}
