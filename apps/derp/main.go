package main

import (
	"context"
	"crypto/tls"
	"errors"
	"flag"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"strings"
	"syscall"
	"time"

	"github.com/prometheus/client_golang/prometheus/promhttp"
	"go.uber.org/zap"
	"golang.org/x/sync/errgroup"

	"uzek.local/derp/derpproto"
	"uzek.local/derp/derpserver"
	"uzek.local/derp/internal/config"
	"uzek.local/derp/internal/health"
	"uzek.local/derp/key"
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
	var verify derpserver.VerifyFunc
	if cfg.VerifyClients {
		// Fail closed: relaying for anyone while the operator asked for
		// verification would be a silent security downgrade.
		if cfg.ControlURL == "" || cfg.VerifyKey == "" {
			sugaredLog.Fatal("verify_clients needs control_url and verify_key (or UZEK_DERP_VERIFY_KEY)")
		}
		if len(cfg.VerifyKey) < 16 {
			sugaredLog.Fatal("verify_key must be at least 16 characters (openssl rand -hex 32)")
		}
		v := &derpserver.ControlVerifier{URL: cfg.ControlURL, Key: cfg.VerifyKey}
		verify = v.Verify
		sugaredLog.Infow("Relaying only for nodes the control plane knows", "control_url", cfg.ControlURL)
	} else {
		sugaredLog.Warn("verify_clients is off: any client that proves a node key can use this relay")
	}

	priv, err := loadPrivateKey(cfg)
	if err != nil {
		sugaredLog.Fatalw("Failed to load DERP private key", "error", err)
	}

	derpServer := derpserver.NewServer(derpserver.Config{
		PrivateKey: priv,
		RegionID:   cfg.Region.ID,
		RegionCode: cfg.Region.Code,
		RegionName: cfg.Region.Name,
		Verify:     verify,
		Logger:     sugaredLog,
	})
	sugaredLog.Infow("DERP server key", "public_key", derpServer.PublicKey().String())

	mux := http.NewServeMux()
	mux.Handle(derpproto.Path, derpServer)
	mux.Handle(derpproto.Path+"/", derpServer)
	mux.Handle("/healthz", health.NewHandler(derpServer, sugaredLog))
	mux.Handle("/metrics", promhttp.Handler())

	httpServer := &http.Server{
		Addr:              cfg.Server.HTTPAddr,
		Handler:           mux,
		ReadHeaderTimeout: 10 * time.Second,
		IdleTimeout:       120 * time.Second,
	}

	httpListener, err := net.Listen("tcp", cfg.Server.HTTPAddr)
	if err != nil {
		sugaredLog.Fatalw("Failed to listen on HTTP address", "addr", cfg.Server.HTTPAddr, "error", err)
	}

	var stunListener net.PacketConn
	if cfg.STUN != "" {
		stunListener, err = net.ListenPacket("udp", cfg.STUN)
		if err != nil {
			sugaredLog.Fatalw("Failed to listen on STUN address", "addr", cfg.STUN, "error", err)
		}
		sugaredLog.Infof("STUN listening on %s", cfg.STUN)
	}

	baseCtx, stopAll := context.WithCancel(context.Background())
	defer stopAll()
	g, ctx := errgroup.WithContext(baseCtx)

	if verify != nil {
		// Drop clients the control plane no longer knows (deleted nodes,
		// expired or rotated keys).
		g.Go(func() error {
			derpServer.Reverify(ctx, time.Minute)
			return nil
		})
	}

	g.Go(func() error {
		var err error
		switch strings.ToLower(cfg.TLS.Mode) {
		case "off":
			sugaredLog.Infof("DERP HTTP server listening on %s (TLS off)", cfg.Server.HTTPAddr)
			err = httpServer.Serve(httpListener)
		case "manual":
			cert, cerr := tls.LoadX509KeyPair(cfg.TLS.CertFile, cfg.TLS.KeyFile)
			if cerr != nil {
				return fmt.Errorf("loading TLS certificate: %w", cerr)
			}
			httpServer.TLSConfig = &tls.Config{
				MinVersion:   tls.VersionTLS12,
				Certificates: []tls.Certificate{cert},
				NextProtos:   []string{"http/1.1"},
			}
			sugaredLog.Infof("DERP HTTPS server listening on %s", cfg.Server.HTTPAddr)
			err = httpServer.ServeTLS(httpListener, "", "")
		default:
			return fmt.Errorf("tls.mode %q is not supported (use manual, or off behind a TLS reverse proxy)", cfg.TLS.Mode)
		}
		if errors.Is(err, http.ErrServerClosed) {
			return nil
		}
		return err
	})

	if stunListener != nil {
		g.Go(func() error {
			return derpServer.RunSTUN(ctx, stunListener)
		})
	}

	g.Go(func() error {
		sigCh := make(chan os.Signal, 1)
		signal.Notify(sigCh, syscall.SIGINT, syscall.SIGTERM)
		select {
		case <-ctx.Done():
		case sig := <-sigCh:
			sugaredLog.Infof("Received signal %s, shutting down...", sig)
		}
		stopAll()
		shutdownCtx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
		defer cancel()
		if stunListener != nil {
			stunListener.Close()
		}
		return httpServer.Shutdown(shutdownCtx)
	})

	if err := g.Wait(); err != nil {
		sugaredLog.Errorw("Server error", "error", err)
		os.Exit(1)
	}

	sugaredLog.Info("DERP server stopped gracefully")
}

// loadPrivateKey returns the configured key, the key from private_key_file
// (creating it when missing), or a new random key.
func loadPrivateKey(cfg *config.Config) (key.Private, error) {
	if cfg.PrivateKey != "" {
		return key.ParsePrivate(strings.TrimSpace(cfg.PrivateKey))
	}
	if cfg.PrivateKeyFile == "" {
		return key.NewPrivate(), nil
	}
	b, err := os.ReadFile(cfg.PrivateKeyFile)
	if err == nil {
		return key.ParsePrivate(strings.TrimSpace(string(b)))
	}
	if !os.IsNotExist(err) {
		return key.Private{}, err
	}
	k := key.NewPrivate()
	if err := os.MkdirAll(filepath.Dir(cfg.PrivateKeyFile), 0o700); err != nil {
		return key.Private{}, err
	}
	if err := os.WriteFile(cfg.PrivateKeyFile, []byte(k.String()+"\n"), 0o600); err != nil {
		return key.Private{}, err
	}
	return k, nil
}
