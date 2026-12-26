// Package speedtest measures how fast two mesh nodes can exchange UDP
// packets through the tunnel, over whatever path (direct or DERP) the mesh
// uses at the moment. meshd answers tests on its mesh address (Server);
// "meshctl hiz" starts one (Run).
//
// UDP rather than TCP: it is what remote desktop video uses, and the
// firewall rule meshd adds on Windows already lets UDP to meshd.exe in.
//
// Every message starts with a 4-byte magic, a type and the test's random
// 8-byte ID. The server does nothing that costs bandwidth until the client
// has echoed a cookie sent to its address, so a forged source address
// cannot aim a test at someone else.
package speedtest

import (
	"encoding/binary"
	"time"
)

// Port is the UDP port of the speed test on a node's mesh address.
const Port = 41113

// Limits of one run. The server refuses more.
const (
	MaxRate     = 1_000_000_000 // bits per second
	MaxDuration = 5 * time.Second
	// packetSize is the UDP payload of data packets: with IP and UDP
	// headers it fits the mesh's 1280-byte MTU.
	packetSize = 1200
)

const (
	magic     = "UZH1"
	headerLen = 4 + 1 + 8
	cookieLen = 16
	// helloLen pads Hello so that the answer is never larger.
	helloLen = 64
)

type msgType byte

const (
	msgHello   msgType = 1 // client: padding
	msgWelcome msgType = 2 // server: cookie
	msgStart   msgType = 3 // client: cookie, run, direction, rate, duration
	msgStarted msgType = 4 // server: run
	msgData    msgType = 5 // sender: run, sequence number, padding
	msgEnd     msgType = 6 // client: cookie, run (the run's sending is over)
	msgReport  msgType = 7 // server: run, packets, bytes, span
	msgEcho    msgType = 8 // client: cookie, 8 bytes
	msgEchoed  msgType = 9 // server: the 8 bytes
	msgBusy    msgType = 10
	msgBye     msgType = 11 // client: cookie (the test is over)
)

// Directions, from the client's side.
const (
	dirUp   byte = 0 // client sends
	dirDown byte = 1 // server sends
)

func encode(t msgType, id uint64, body ...any) []byte {
	b := make([]byte, 0, 64)
	b = append(b, magic...)
	b = append(b, byte(t))
	b = binary.BigEndian.AppendUint64(b, id)
	for _, v := range body {
		switch v := v.(type) {
		case []byte:
			b = append(b, v...)
		case byte:
			b = append(b, v)
		case uint32:
			b = binary.BigEndian.AppendUint32(b, v)
		case uint64:
			b = binary.BigEndian.AppendUint64(b, v)
		}
	}
	return b
}

func decode(b []byte) (t msgType, id uint64, body []byte, ok bool) {
	if len(b) < headerLen || string(b[:4]) != magic {
		return 0, 0, nil, false
	}
	return msgType(b[4]), binary.BigEndian.Uint64(b[5:headerLen]), b[headerLen:], true
}

// counter counts one run's data packets at the receiver.
type counter struct {
	packets     uint64
	bytes       uint64
	first, last time.Time
}

func (c *counter) add(n int, now time.Time) {
	if c.packets == 0 {
		c.first = now
	}
	c.packets++
	c.bytes += uint64(n)
	c.last = now
}

// rate is the arrival rate in bits per second. The first packet only
// starts the clock.
func rate(packets, bytes uint64, span time.Duration) float64 {
	if packets < 2 || span <= 0 {
		return 0
	}
	return float64(bytes) * float64(packets-1) / float64(packets) * 8 / span.Seconds()
}

// send paces packets of one run at bps for d and returns how many it sent.
func send(write func([]byte) error, id uint64, run uint32, bps uint64, d time.Duration, stop <-chan struct{}) uint32 {
	pkt := encode(msgData, id, run, uint32(0))
	seqAt := len(pkt) - 4
	pkt = append(pkt, make([]byte, packetSize-len(pkt))...)
	total := uint32(float64(bps) * d.Seconds() / (packetSize * 8))
	total = max(total, 2)
	start := time.Now()
	var seq uint32
	for seq < total {
		select {
		case <-stop:
			return seq
		default:
		}
		due := min(total, uint32(time.Since(start).Seconds()/d.Seconds()*float64(total))+1)
		for ; seq < due; seq++ {
			binary.BigEndian.PutUint32(pkt[seqAt:], seq)
			if write(pkt) != nil {
				return seq
			}
		}
		if time.Since(start) > d+time.Second {
			break // cannot keep up: the rate is beyond this machine
		}
		time.Sleep(time.Millisecond)
	}
	return seq
}
