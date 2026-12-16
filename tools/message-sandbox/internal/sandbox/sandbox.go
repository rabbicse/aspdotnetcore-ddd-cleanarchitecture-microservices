// Package sandbox wires the adapters to the use cases and runs the SMTP and HTTP servers together.
package sandbox

import (
	"context"
	"crypto/tls"
	"fmt"
	"log/slog"
	"net"
	"time"

	"golang.org/x/sync/errgroup"

	sandboxhttp "github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/http"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/smtp"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/store/memory"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/store/postgres"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/platform"
)

// Run serves HTTP on httpListener and SMTP on smtpListener until ctx ends. It closes both listeners.
func Run(ctx context.Context, cfg config.Config, log *slog.Logger, httpListener, smtpListener net.Listener) error {
	store, closeStore, err := openStore(ctx, cfg, log)
	if err != nil {
		_ = httpListener.Close()
		_ = smtpListener.Close()
		return err
	}
	defer closeStore()

	var tlsConfig *tls.Config
	if cfg.TLSCertFile != "" {
		cert, err := tls.LoadX509KeyPair(cfg.TLSCertFile, cfg.TLSKeyFile)
		if err != nil {
			_ = httpListener.Close()
			_ = smtpListener.Close()
			return fmt.Errorf("loading the TLS key pair: %w", err)
		}
		tlsConfig = &tls.Config{Certificates: []tls.Certificate{cert}, MinVersion: tls.VersionTLS12}
	}

	chaos := app.Chaos{Delay: cfg.SMTPDelay, FailureRate: cfg.FailureRate}
	if chaos.Enabled() {
		log.Warn("SMTP chaos is on", "delay", cfg.SMTPDelay.String(), "failure_rate", cfg.FailureRate)
	}

	service := app.NewService(store)
	smtpServer := smtp.New(service, smtp.Options{Hostname: cfg.SMTPHostname, TLS: tlsConfig, Chaos: chaos}, log)

	g, ctx := errgroup.WithContext(ctx)
	g.Go(func() error {
		log.Info("smtp listening", "addr", smtpListener.Addr().String(), "starttls", tlsConfig != nil)
		return smtpServer.Serve(smtpListener)
	})
	g.Go(func() error {
		<-ctx.Done()
		shutdown, cancel := context.WithTimeout(context.Background(), 10*time.Second+cfg.SMTPDelay)
		defer cancel()
		return smtpServer.Shutdown(shutdown)
	})
	g.Go(func() error {
		return platform.Serve(ctx, log, httpListener, sandboxhttp.NewHandler(service, cfg.CORSOrigins, log))
	})
	return g.Wait()
}

func openStore(ctx context.Context, cfg config.Config, log *slog.Logger) (app.Store, func(), error) {
	if cfg.PostgresDSN == "" {
		log.Info("store: in memory", "max_messages", cfg.MaxMessages)
		return memory.New(cfg.MaxMessages), func() {}, nil
	}

	var store *postgres.Store
	err := platform.Retry(ctx, log, "connecting to postgres", func(ctx context.Context) error {
		s, err := postgres.Open(ctx, cfg.PostgresDSN)
		store = s
		return err
	})
	if err != nil {
		return nil, nil, err
	}
	log.Info("store: postgres")
	return store, store.Close, nil
}
