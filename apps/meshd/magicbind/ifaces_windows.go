package magicbind

import (
	"net/netip"

	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// listInterfaces reads every adapter and its addresses with one system
// query. (net.Interfaces followed by Interface.Addrs repeats the whole
// query once per adapter, which is slow on PCs with many virtual adapters.)
func listInterfaces() ([]localInterface, error) {
	const flags = winipcfg.GAAFlagSkipAnycast | winipcfg.GAAFlagSkipMulticast | winipcfg.GAAFlagSkipDNSServer
	aas, err := winipcfg.GetAdaptersAddresses(windows.AF_UNSPEC, flags)
	if err != nil {
		return nil, err
	}
	var out []localInterface
	for _, aa := range aas {
		if aa.OperStatus != winipcfg.IfOperStatusUp {
			continue
		}
		li := localInterface{name: aa.FriendlyName(), loopback: aa.IfType == winipcfg.IfTypeSoftwareLoopback}
		for ua := aa.FirstUnicastAddress; ua != nil; ua = ua.Next {
			if a, ok := netip.AddrFromSlice(ua.Address.IP()); ok {
				li.addrs = append(li.addrs, a.Unmap())
			}
		}
		out = append(out, li)
	}
	return out, nil
}
