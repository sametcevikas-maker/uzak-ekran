//go:build unix

package magicbind

import (
	"net"
	"testing"

	"golang.org/x/sys/unix"
)

func receiveBuffer(t *testing.T, c *net.UDPConn) (n int) {
	t.Helper()
	rc, err := c.SyscallConn()
	if err != nil {
		t.Fatal(err)
	}
	rc.Control(func(fd uintptr) { n, err = unix.GetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_RCVBUF) })
	if err != nil {
		t.Fatal(err)
	}
	return n
}
