package magicbind

import "golang.org/x/sys/unix"

func setSocketBuffers(fd uintptr) {
	for _, opt := range []int{
		unix.SO_RCVBUF, unix.SO_SNDBUF, // up to net.core.{r,w}mem_max
		unix.SO_RCVBUFFORCE, unix.SO_SNDBUFFORCE, // beyond it, with CAP_NET_ADMIN
	} {
		_ = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, opt, socketBufferSize)
	}
}
