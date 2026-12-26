// Command telefontaklidi stands in for a phone with the WireGuard app in
// e2e-control.sh: it runs a configuration from "meshctl telefon ekle" and
// pings a mesh address.
//
//	telefontaklidi [-endpoint host:port] [-timeout 10s] telefon.conf 100.64.0.2
package main

import (
	"flag"
	"fmt"
	"log"
	"net/netip"
	"os"
	"time"

	"uzek.local/meshd/internal/phonesim"
)

func main() {
	log.SetFlags(0)
	endpoint := flag.String("endpoint", "", "use this gateway address instead of the configured one")
	timeout := flag.Duration("timeout", 10*time.Second, "how long to wait for an answer")
	flag.Parse()
	if flag.NArg() != 2 {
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
	rtt, err := p.Ping(ip, *timeout)
	if err != nil {
		log.Print(err)
		p.Close()
		os.Exit(1)
	}
	fmt.Printf("%s -> %s: %.2f ms\n", p.Addr, ip, float64(rtt.Microseconds())/1000)
}
