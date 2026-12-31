// Command telefontaklidi stands in for a phone with the WireGuard app in the
// end-to-end tests: it runs a configuration from "meshctl telefon ekle" and
// pings a mesh address, or with -udp sends datagrams to a port there until one
// comes back. -dinle is the other end of that: a program on a PC that answers
// UDP on any free port, which it prints.
//
//	telefontaklidi [-endpoint host:port] [-timeout 10s] [-udp port] telefon.conf 100.64.0.2
//	telefontaklidi -dinle
package main

import (
	"flag"
	"fmt"
	"log"
	"net"
	"net/netip"
	"os"
	"time"

	"uzek.local/meshd/internal/phonesim"
)

func main() {
	log.SetFlags(0)
	endpoint := flag.String("endpoint", "", "use this gateway address instead of the configured one")
	timeout := flag.Duration("timeout", 10*time.Second, "how long to wait for an answer")
	udp := flag.Uint("udp", 0, "send UDP to this port instead of a ping")
	listen := flag.Bool("dinle", false, "answer UDP on a free port of this computer")
	flag.Parse()
	if *listen {
		log.Fatal(echo())
	}
	if flag.NArg() != 2 || *udp > 65535 {
		flag.Usage()
		os.Exit(2)
	}
	conf, err := os.ReadFile(flag.Arg(0))
	if err != nil {
		log.Fatal(err)
	}
	ip, err := netip.ParseAddr(flag.Arg(1))
	if err != nil {
		log.Fatal(err)
	}
	p, err := phonesim.Start(string(conf), *endpoint)
	if err != nil {
		log.Fatal(err)
	}
	defer p.Close()
	var rtt time.Duration
	if *udp != 0 {
		rtt, err = askUDP(p, netip.AddrPortFrom(ip, uint16(*udp)), *timeout)
	} else {
		rtt, err = p.Ping(ip, *timeout)
	}
	if err != nil {
		log.Print(err)
		p.Close()
		os.Exit(1)
	}
	fmt.Printf("%s -> %s: %.2f ms\n", p.Addr, ip, float64(rtt.Microseconds())/1000)
}

// askUDP sends a datagram every 200 ms until one is answered or timeout passes.
func askUDP(p *phonesim.Phone, to netip.AddrPort, timeout time.Duration) (time.Duration, error) {
	c, err := p.Net.DialUDPAddrPort(netip.AddrPort{}, to)
	if err != nil {
		return 0, err
	}
	defer c.Close()
	for deadline := time.Now().Add(timeout); time.Now().Before(deadline); {
		start := time.Now()
		if _, err := c.Write([]byte("telefon")); err != nil {
			return 0, err
		}
		_ = c.SetReadDeadline(start.Add(200 * time.Millisecond))
		if _, err := c.Read(make([]byte, 1500)); err == nil {
			return time.Since(start), nil
		}
	}
	return 0, fmt.Errorf("no UDP answer from %s within %v", to, timeout)
}

func echo() error {
	c, err := net.ListenUDP("udp", nil)
	if err != nil {
		return err
	}
	fmt.Println(c.LocalAddr().(*net.UDPAddr).Port)
	buf := make([]byte, 1500)
	for {
		n, from, err := c.ReadFromUDPAddrPort(buf)
		if err != nil {
			continue // Windows reports a port that closed on the other side here
		}
		_, _ = c.WriteToUDPAddrPort(buf[:n], from)
	}
}
