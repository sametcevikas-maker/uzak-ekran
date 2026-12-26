//go:build !windows

package magicbind

import (
	"net"
	"net/netip"
)

// listInterfaces reads the interfaces that are up and their addresses.
func listInterfaces() ([]localInterface, error) {
	ifaces, err := net.Interfaces()
	if err != nil {
		return nil, err
	}
	var out []localInterface
	for _, ifc := range ifaces {
		if ifc.Flags&net.FlagUp == 0 {
			continue
		}
		addrs, err := ifc.Addrs()
		if err != nil {
			continue
		}
		li := localInterface{name: ifc.Name, loopback: ifc.Flags&net.FlagLoopback != 0}
		for _, a := range addrs {
			if ipn, ok := a.(*net.IPNet); ok {
				if ip, ok := netip.AddrFromSlice(ipn.IP); ok {
					li.addrs = append(li.addrs, ip.Unmap())
				}
			}
		}
		out = append(out, li)
	}
	return out, nil
}
