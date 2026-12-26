package magicbind

import (
	"net"
	"testing"

	"golang.org/x/sys/windows"
)

func receiveBuffer(t *testing.T, c *net.UDPConn) (n int) {
	t.Helper()
	rc, err := c.SyscallConn()
	if err != nil {
		t.Fatal(err)
	}
	rc.Control(func(fd uintptr) {
		n, err = windows.GetsockoptInt(windows.Handle(fd), windows.SOL_SOCKET, windows.SO_RCVBUF)
	})
	if err != nil {
		t.Fatal(err)
	}
	return n
}
