package filter

import (
	"golang.zx2c4.com/wireguard/tun"
)

// Wrap returns a tun.Device that applies f: packets written to dev (from
// peers) are filtered, packets read from it (sent by this node) are
// tracked.
func Wrap(dev tun.Device, f *Filter) tun.Device {
	return &device{Device: dev, f: f}
}

type device struct {
	tun.Device
	f *Filter
}

func (d *device) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	n, err := d.Device.Read(bufs, sizes, offset)
	for i := range n {
		d.f.Outbound(bufs[i][offset : offset+sizes[i]])
	}
	return n, err
}

func (d *device) Write(bufs [][]byte, offset int) (int, error) {
	var kept [][]byte // nil while every packet passes
	for i, b := range bufs {
		if d.f.Inbound(b[offset:]) {
			if kept != nil {
				kept = append(kept, b)
			}
			continue
		}
		if kept == nil {
			kept = append(make([][]byte, 0, len(bufs)), bufs[:i]...)
		}
	}
	if kept == nil {
		kept = bufs
	}
	if len(kept) == 0 {
		return len(bufs), nil
	}
	if _, err := d.Device.Write(kept, offset); err != nil {
		return 0, err
	}
	return len(bufs), nil
}
