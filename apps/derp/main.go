package main

import (
	"context"
	"crypto/tls"
	"flag"
	"net"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"github.com/prometheus/client_golang/prometheus/promhttp"
	"go.uber.org/zap"
	"golang.org/x/sync/errgroup"

	"uzek.local/derp/internal/config"
	"uzek.local/derp/internal/health"
	"uzek.local/derp/internal/metrics"
	"uzek.local/derp/internal/server"
)

var (
	version   = "dev"
	commit    = "none"
	buildTime = "unknown"
)

func main() {
	var configPath string
	flag.StringVar(&configPath, "config", "config.yaml", "Path to configuration file")
	flag.Parse()

	log, _ := zap.NewProduction()
	defer log.Sync()
	sugaredLog := log.Sugar()

	sugaredLog.Infof("Starting Uzak Ekran DERP Server v%s (commit: %s, built: %s)", version, commit, buildTime)

	cfg, err := config.Load(configPath)
	if err != nil {
		sugaredLog.Fatalw("Failed to load config", "error", err)
	}

	// Initialize metrics
	metrics.Init(metrics.Config{
		Enabled: cfg.Metrics.Enabled,
		Port:    cfg.Metrics.Port,
	})

	// Create DERP server
	derpServer := server.NewServer(server.Config{
		RegionID:   cfg.Region.ID,
		RegionCode: cfg.Region.Code,
		RegionName: cfg.Region.Name,
		STUNAddr:   cfg.STUN,
		Logger:     sugaredLog,
	})

	// HTTP handler for DERP over HTTP/2
	httpHandler := server.NewHTTPHandler(derpServer)

	// Health check HTTP handler
	healthHandler := health.NewHandler(derpServer, sugaredLog)

	// Main HTTP mux
	mux := http.NewServeMux()
	mux.Handle("/derp/", httpHandler)
	mux.Handle("/healthz", healthHandler)
	mux.Handle("/metrics", promhttp.Handler())

	// TLS config
	tlsConfig := &tls.Config{
		MinVersion: tls.VersionTLS12,
		NextProtos: []string{"h2", "http/1.1"},
	}

	// Load certificates if not using Let's Encrypt
	if cfg.TLS.Mode != "letsencrypt" && cfg.TLS.CertFile != "" && cfg.TLS.KeyFile != "" {
		cert, err := tls.LoadX509KeyPair(cfg.TLS.CertFile, cfg.TLS.KeyFile)
		if err != nil {
			sugaredLog.Fatalw("Failed to load TLS certificate", "error", err)
		}
		tlsConfig.Certificates = []tls.Certificate{cert}
	}

	// HTTP server
	httpServer := &http.Server{
		Addr:              cfg.Server.HTTPAddr,
		Handler:           mux,
		TLSConfig:         tlsConfig,
		ReadHeaderTimeout: 10 * time.Second,
		WriteTimeout:      30 * time.Second,
		IdleTimeout:       120 * time.Second,
	}

	// Create listeners
	httpListener, err := net.Listen("tcp", cfg.Server.HTTPAddr)
	if err != nil {
		sugaredLog.Fatalw("Failed to listen on HTTP address", "addr", cfg.Server.HTTPAddr, "error", err)
	}

	// Also listen for STUN (if enabled)
	var stunListener net.PacketConn
	if cfg.STUN != "" {
		stunListener, err = net.ListenPacket("udp", cfg.STUN)
		if err != nil {
			sugaredLog.Fatalw("Failed to listen on STUN address", "addr", cfg.STUN, "error", err)
		}
		defer stunListener.Close()
		sugaredLog.Infof("STUN listening on %s", cfg.STUN)
	}

	g, ctx := errgroup.WithContext(context.Background())

	// Start HTTP server
	g.Go(func() error {
		sugaredLog.Infof("DERP HTTP server listening on %s", cfg.Server.HTTPAddr)
		if cfg.TLS.Mode == "letsencrypt" {
			return httpServer.ServeTLS(httpListener, "", "")
		}
		return httpServer.ServeTLS(httpListener, cfg.TLS.CertFile, cfg.TLS.KeyFile)
	})

	// Start STUN server if enabled
	if stunListener != nil {
		g.Go(func() error {
			return derpServer.RunSTUN(ctx, stunListener)
		})
	}

	// Wait for shutdown signal
	g.Go(func() error {
		sigCh := make(chan os.Signal, 1)
		signal.Notify(sigCh, syscall.SIGINT, syscall.SIGTERM)
		select {
		case <-ctx.Done():
			return ctx.Err()
		case sig := <-sigCh:
			sugaredLog.Infof("Received signal %s, shutting down...", sig)
			shutdownCtx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
			defer cancel()
			return httpServer.Shutdown(shutdownCtx)
		}
	})

	if err := g.Wait(); err != nil {
		sugaredLog.Errorw("Server error", "error", err)
		os.Exit(1)
	}

	sugaredLog.Info("DERP server stopped gracefully")
}