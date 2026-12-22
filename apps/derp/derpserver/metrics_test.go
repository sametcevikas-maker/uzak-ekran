package derpserver

import (
	"context"
	"testing"
	"time"

	"github.com/coder/websocket"
	"github.com/prometheus/client_golang/prometheus"

	"uzek.local/derp/derpclient"
	"uzek.local/derp/derpproto"
	"uzek.local/derp/key"
)

// getMetricValue reads a metric value from the default registry using testutil.
func getMetricValue(name string) float64 {
	gatherer := prometheus.DefaultGatherer
	metricFamilies, err := gatherer.Gather()
	if err != nil {
		panic(err)
	}
	for _, mf := range metricFamilies {
		if mf.GetName() == name {
			if len(mf.GetMetric()) > 0 {
				if mf.GetMetric()[0].GetCounter() != nil {
					return mf.GetMetric()[0].GetCounter().GetValue()
				}
				if mf.GetMetric()[0].GetGauge() != nil {
					return mf.GetMetric()[0].GetGauge().GetValue()
				}
			}
		}
	}
	return 0
}

// getCounterVecValue reads a CounterVec metric value with a specific label.
func getCounterVecValue(name, label string) float64 {
	gatherer := prometheus.DefaultGatherer
	metricFamilies, err := gatherer.Gather()
	if err != nil {
		panic(err)
	}
	for _, mf := range metricFamilies {
		if mf.GetName() == name {
			for _, m := range mf.GetMetric() {
				labels := m.GetLabel()
				for _, l := range labels {
					if l.GetName() == "reason" && l.GetValue() == label {
						if m.GetCounter() != nil {
							return m.GetCounter().GetValue()
						}
					}
				}
			}
		}
	}
	return 0
}

func TestMetrics_Connections(t *testing.T) {
	// Read initial values
	initConnsTotal := getMetricValue("derp_connections_total")
	initActiveConns := getMetricValue("derp_active_connections")

	s, url := newTestServer(t, Config{RegionID: 1, RegionCode: "test"})

	// Connect two clients
	a, b := key.NewPrivate(), key.NewPrivate()
	ca := dial(t, url, a)
	_ = dial(t, url, b)
	waitClients(t, s, 2)

	// Check ConnectionsTotal +2
	wantConnsTotal := initConnsTotal + 2
	if got := getMetricValue("derp_connections_total"); got != wantConnsTotal {
		t.Errorf("ConnectionsTotal = %v, want %v (delta +2)", got, wantConnsTotal)
	}

	// Check ActiveConnections +2
	wantActiveConns := initActiveConns + 2
	if got := getMetricValue("derp_active_connections"); got != wantActiveConns {
		t.Errorf("ActiveConnections = %v, want %v (delta +2)", got, wantActiveConns)
	}

	// Close one client
	ca.Close()

	// Wait for ActiveConnections to drop by 1 (up to 5s, 10ms intervals)
	deadline := time.Now().Add(5 * time.Second)
	wantActiveConnsAfterClose := wantActiveConns - 1
	for {
		if getMetricValue("derp_active_connections") == wantActiveConnsAfterClose {
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("ActiveConnections did not drop to %v within 5s (got %v)", wantActiveConnsAfterClose, getMetricValue("derp_active_connections"))
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func TestMetrics_PacketRelay(t *testing.T) {
	s, url := newTestServer(t, Config{RegionID: 1, RegionCode: "test"})
	a, b := key.NewPrivate(), key.NewPrivate()
	ca := dial(t, url, a)
	cb := dial(t, url, b)
	waitClients(t, s, 2)

	// Read initial values
	initPacketsRelayed := getMetricValue("derp_packets_relayed_total")
	initBytesRelayed := getMetricValue("derp_bytes_relayed_total")

	// Send a packet from A to B
	msg := []byte("test-payload-12345")
	if err := ca.Send(b.Public(), msg); err != nil {
		t.Fatal(err)
	}
	// Wait for packet to be received
	if _, ok := recv(t, cb).(*derpclient.ReceivedPacket); !ok {
		t.Fatal("did not receive packet")
	}

	// Check PacketsRelayed +1
	if got := getMetricValue("derp_packets_relayed_total"); got != initPacketsRelayed+1 {
		t.Errorf("PacketsRelayed = %v, want %v (delta +1)", got, initPacketsRelayed+1)
	}

	// Check BytesRelayed +len(msg)
	if got := getMetricValue("derp_bytes_relayed_total"); got != initBytesRelayed+float64(len(msg)) {
		t.Errorf("BytesRelayed = %v, want %v (delta +%d)", got, initBytesRelayed+float64(len(msg)), len(msg))
	}
}

func TestMetrics_PacketDroppedNotHere(t *testing.T) {
	s, url := newTestServer(t, Config{RegionID: 1, RegionCode: "test"})
	a := key.NewPrivate()
	ca := dial(t, url, a)
	waitClients(t, s, 1)

	// Read initial values
	initPacketsRelayed := getMetricValue("derp_packets_relayed_total")
	initDroppedNotHere := getCounterVecValue("derp_packets_dropped_total", "not_here")

	// Send to a key that's not connected
	nobody := key.NewPrivate().Public()
	if err := ca.Send(nobody, []byte("x")); err != nil {
		t.Fatal(err)
	}
	// Expect PeerGone
	if _, ok := recv(t, ca).(*derpclient.PeerGone); !ok {
		t.Fatal("expected PeerGone")
	}

	// Check PacketsRelayed unchanged
	if got := getMetricValue("derp_packets_relayed_total"); got != initPacketsRelayed {
		t.Errorf("PacketsRelayed changed = %v, want %v (unchanged)", got, initPacketsRelayed)
	}

	// Check PacketsDropped{reason="not_here"} +1
	if got := getCounterVecValue("derp_packets_dropped_total", "not_here"); got != initDroppedNotHere+1 {
		t.Errorf("PacketsDropped{not_here} = %v, want %v (delta +1)", got, initDroppedNotHere+1)
	}
}

func TestMetrics_HandshakeFailure(t *testing.T) {
	_, url := newTestServer(t, Config{RegionID: 1, RegionCode: "test"})

	// Read initial value
	initHandshakeFailures := getMetricValue("derp_handshake_failures_total")

	// Attempt handshake with wrong key proof (forged ClientHello)
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	conn, _, err := websocket.Dial(ctx, url, &websocket.DialOptions{Subprotocols: []string{derpproto.Subprotocol}})
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close(websocket.StatusNormalClosure, "")

	_, hello, err := conn.Read(ctx)
	if err != nil {
		t.Fatal(err)
	}
	_, serverPub, challenge, err := derpproto.DecodeServerHello(hello)
	if err != nil {
		t.Fatal(err)
	}
	attacker := key.NewPrivate()
	victim := key.NewPrivate().Public()
	ch, _ := derpproto.EncodeClientHello(attacker, serverPub, challenge, derpproto.ClientInfo{Version: 1})
	copy(ch[1:1+key.Len], victim[:]) // claim victim's key
	if err := conn.Write(ctx, websocket.MessageBinary, ch); err != nil {
		t.Fatal(err)
	}
	// Read error response
	_, f, err := conn.Read(ctx)
	if err == nil && derpproto.FrameType(f[0]) != derpproto.FrameError {
		t.Fatalf("server accepted forged key proof (frame %x)", f[0])
	}

	// Check HandshakeFailures +1
	if got := getMetricValue("derp_handshake_failures_total"); got != initHandshakeFailures+1 {
		t.Errorf("HandshakeFailures = %v, want %v (delta +1)", got, initHandshakeFailures+1)
	}
}
