//go:build !linux && !darwin && !windows

package ostun

import (
	"errors"
	"runtime"

	"golang.zx2c4.com/wireguard/tun"
)

func open(Options) (tun.Device, Router, error) {
	return nil, nil, errors.New("ostun: no system TUN support on " + runtime.GOOS + "; use \"tun\": \"userspace\"")
}
