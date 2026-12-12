// Package metrics holds the DERP server's Prometheus metrics.
package metrics

import (
	"github.com/prometheus/client_golang/prometheus"
	"github.com/prometheus/client_golang/prometheus/promauto"
)

var (
	// ConnectionsTotal counts accepted, authenticated client connections.
	ConnectionsTotal = promauto.NewCounter(prometheus.CounterOpts{
		Name: "derp_connections_total",
		Help: "Total number of authenticated DERP connections",
	})
	// ActiveConnections is the number of connected clients.
	ActiveConnections = promauto.NewGauge(prometheus.GaugeOpts{
		Name: "derp_active_connections",
		Help: "Number of active DERP connections",
	})
	// HandshakeFailures counts connections that failed the key proof or
	// client verification.
	HandshakeFailures = promauto.NewCounter(prometheus.CounterOpts{
		Name: "derp_handshake_failures_total",
		Help: "DERP connections that failed the handshake",
	})
	// PacketsRelayed counts packets delivered to a connected destination.
	PacketsRelayed = promauto.NewCounter(prometheus.CounterOpts{
		Name: "derp_packets_relayed_total",
		Help: "Packets relayed to a connected destination",
	})
	// BytesRelayed counts payload bytes relayed.
	BytesRelayed = promauto.NewCounter(prometheus.CounterOpts{
		Name: "derp_bytes_relayed_total",
		Help: "Payload bytes relayed",
	})
	// PacketsDropped counts packets that could not be delivered.
	PacketsDropped = promauto.NewCounterVec(prometheus.CounterOpts{
		Name: "derp_packets_dropped_total",
		Help: "Packets dropped, by reason",
	}, []string{"reason"})
	// STUNRequests counts STUN binding requests answered.
	STUNRequests = promauto.NewCounter(prometheus.CounterOpts{
		Name: "derp_stun_requests_total",
		Help: "STUN binding requests answered",
	})
	// ConnectionDuration observes how long clients stay connected.
	ConnectionDuration = promauto.NewHistogram(prometheus.HistogramOpts{
		Name:    "derp_connection_duration_seconds",
		Help:    "Connection duration in seconds",
		Buckets: []float64{1, 10, 60, 600, 3600, 6 * 3600, 24 * 3600},
	})
)
