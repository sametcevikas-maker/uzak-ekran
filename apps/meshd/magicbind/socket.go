package magicbind

import (
	"context"
	"net"
	"net/netip"
	"strconv"
	"syscall"
)

// socketBufferSize is asked for in both directions of the UDP sockets, the
// same as wireguard-go's own bind does. The operating systems' defaults
// (64 KiB on Windows) hold about 50 packets: a burst that arrives while the
// receiver is busy decrypting is dropped, and TCP inside the tunnel slows
// down. On a simulated 500 Mbit/s path with 50 ms of round trip a 64 KiB
// buffer cut throughput from about 430 to 200 Mbit/s.
const socketBufferSize = 7 << 20

// listenUDP opens a UDP socket ("udp4" or "udp6") on every address with
// large buffers. The operating system may give less than asked for (Linux:
// net.core.rmem_max without CAP_NET_ADMIN); that only costs speed.
func listenUDP(network string, port uint16) (*net.UDPConn, error) {
	lc := net.ListenConfig{Control: func(_, _ string, c syscall.RawConn) error {
		_ = c.Control(setSocketBuffers)
		return nil
	}}
	pc, err := lc.ListenPacket(context.Background(), network, ":"+strconv.Itoa(int(port)))
	if err != nil {
		return nil, err
	}
	return pc.(*net.UDPConn), nil
}

// localInterface is a network interface that is up, with its addresses.
type localInterface struct {
	name     string
	loopback bool
	addrs    []netip.Addr
}
