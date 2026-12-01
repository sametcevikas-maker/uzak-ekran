package metrics

import (
	"github.com/prometheus/client_golang/prometheus"
	"github.com/prometheus/client_golang/prometheus/promauto"
)

var (
	derpConnectionsTotal = promauto.NewCounter(
		prometheus.CounterOpts{
			Name: "derp_connections_total",
			Help: "Total number of DERP connections",
		},
	)

	derpActiveConnections = promauto.NewGauge(
		prometheus.GaugeOpts{
			Name: "derp_active_connections",
			Help: "Number of active DERP connections",
		},
	)

	derpBytesReceived = promauto.NewCounter(
		prometheus.CounterOpts{
			Name: "derp_bytes_received_total",
			Help: "Total bytes received",
		},
	)

	derpBytesSent = promauto.NewCounter(
		prometheus.CounterOpts{
			Name: "derp_bytes_sent_total",
			Help: "Total bytes sent",
		},
	)

	derpMessagesReceived = promauto.NewCounter(
		prometheus.CounterOpts{
			Name: "derp_messages_received_total",
			Help: "Total messages received",
		},
	)

	derpMessagesSent = promauto.NewCounter(
		prometheus.CounterOpts{
			Name: "derp_messages_sent_total",
			Help: "Total messages sent",
		},
	)

	derpConnectionDuration = promauto.NewHistogram(
		prometheus.HistogramOpts{
			Name:    "derp_connection_duration_seconds",
			Help:    "Connection duration in seconds",
			Buckets: prometheus.DefBuckets,
		},
	)
)

type Config struct {
	Enabled bool `yaml:"enabled"`
	Port    int  `yaml:"port"`
}

func Init(cfg Config) {
	if !cfg.Enabled {
		return
	}
	// Metrics are initialized via promauto
}

func Callback(metrics map[string]interface{}) {
	if active, ok := metrics["active_connections"].(int); ok {
		derpActiveConnections.Set(float64(active))
	}
	if bytesRecv, ok := metrics["bytes_received"].(int64); ok {
		derpBytesReceived.Add(float64(bytesRecv))
	}
	if bytesSent, ok := metrics["bytes_sent"].(int64); ok {
		derpBytesSent.Add(float64(bytesSent))
	}
}