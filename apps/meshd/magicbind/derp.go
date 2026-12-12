package magicbind

import (
	"context"
	"sync"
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

func (d *derpConn) run() {
	defer d.b.wg.Done()
	backoff := 100 * time.Millisecond
	for {
		select {
		case <-d.stop:
			return
		default:
		}
		ctx, cancel := context.WithTimeout(context.Background(), derpDialTimeout)
		go func() {
			select {
			case <-d.stop:
				cancel()
			case <-ctx.Done():
			}
		}()
		c, err := derpclient.Dial(ctx, d.url, d.b.opts.PrivateKey, derpclient.Options{
			TLSConfig: d.b.opts.DERPTLS,
			Token:     d.b.opts.DERPToken,
			ServerKey: d.b.derpServerKey(d.url),
		})
		cancel()
		if err != nil {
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
			}
			backoff = min(backoff*2, derpMaxBackoff)
			continue
		}
		backoff = 100 * time.Millisecond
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

// serve runs one connection until it fails or the conn is stopped.
func (d *derpConn) serve(c *derpclient.Client) {
	defer c.Close()
	recvErr := make(chan error, 1)
	var lastPong time.Time
	var pongMu sync.Mutex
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
				pongMu.Lock()
				lastPong = time.Now()
				pongMu.Unlock()
			}
		}
	}()

	keepalive := time.NewTicker(derpKeepalive)
	defer keepalive.Stop()
	var pingSent time.Time
	for {
		select {
		case <-d.stop:
			return
		case err := <-recvErr:
			d.b.logf("magicbind: DERP %s connection lost: %v", d.url, err)
			return
		case out := <-d.sendCh:
			if err := c.Send(out.dst, out.pkt); err != nil {
				d.b.logf("magicbind: DERP %s send failed: %v", d.url, err)
				return
			}
		case now := <-keepalive.C:
			pongMu.Lock()
			lp := lastPong
			pongMu.Unlock()
			if !pingSent.IsZero() && lp.Before(pingSent) && now.Sub(pingSent) > derpPongTimeout {
				d.b.logf("magicbind: DERP %s stopped answering, reconnecting", d.url)
				return
			}
			pingSent = now
			if err := c.Ping(uint64(now.UnixNano())); err != nil {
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
