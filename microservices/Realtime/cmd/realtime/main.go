// Command realtime pushes small notifications (ids and statuses) about a user's own KYC and wallet events to their
// WebSocket connections.
package main

import (
	"context"
	"errors"
	"log/slog"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	"golang.org/x/sync/errgroup"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/platform"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/telemetry"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/ws"
)

func main() {
	platform.RunHealthcheckIfAsked(envOr("REALTIME_HTTP_ADDR", ":8080"))

	log := platform.Logger("realtime")
	if err := run(log); err != nil {
		log.Error("realtime stopped", "error", err)
		os.Exit(1)
	}
}

func run(log *slog.Logger) error {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	cfg, err := config.Load()
	if err != nil {
		return err
	}

	shutdownTracing, err := telemetry.Setup(ctx, "realtime")
	if err != nil {
		return err
	}
	defer func() {
		flushCtx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		_ = shutdownTracing(flushCtx)
	}()

	opts := kafka.Options(cfg.Kafka)
	if err := platform.Retry(ctx, log, "creating the owners topic", func(ctx context.Context) error {
		return kafka.EnsureOwnersTopic(ctx, opts)
	}); err != nil {
		return err
	}

	owners := push.NewOwners()
	hub := push.NewHub(push.Limits{
		MaxConnections:         cfg.WebSocket.MaxConnections,
		MaxConnectionsPerOwner: cfg.WebSocket.MaxConnectionsPerOwner,
		SendBuffer:             cfg.WebSocket.SendBuffer,
	})

	indexer, err := kafka.NewIndexer(opts, log)
	if err != nil {
		return err
	}
	defer indexer.Close()
	loader, err := kafka.NewLoader(opts, owners, log)
	if err != nil {
		return err
	}
	defer loader.Close()
	dispatcher, err := kafka.NewDispatcher(opts, owners, hub, log)
	if err != nil {
		return err
	}
	defer dispatcher.Close()

	wsOpts := ws.Options{
		OriginPatterns: cfg.WebSocket.AllowedOrigins,
		PingInterval:   cfg.WebSocket.PingInterval,
		WriteTimeout:   cfg.WebSocket.WriteTimeout,
	}
	if cfg.Auth.Enabled {
		wsOpts.Verifier = auth.New(auth.Options{
			Authority: cfg.Auth.Authority,
			Issuer:    cfg.Auth.Issuer,
			Audiences: cfg.Auth.Audiences,
			ClockSkew: cfg.Auth.ClockSkew,
		}, log)
		log.Info("token verification on", "authority", cfg.Auth.Authority, "operator_permission", ws.Permission)
	} else {
		log.Warn("token verification off: anyone may listen (development only)")
	}

	handler := Routes(ws.NewHandler(hub, wsOpts, log), func(ctx context.Context) error {
		if !loader.Ready() {
			return errors.New("owner index still loading")
		}
		return dispatcher.Ping(ctx)
	}, log)

	group, ctx := errgroup.WithContext(ctx)
	group.Go(func() error { return indexer.Run(ctx) })
	group.Go(func() error { return loader.Run(ctx) })
	group.Go(func() error { return dispatcher.Run(ctx) })
	group.Go(func() error { return platform.Serve(ctx, log, cfg.HTTPAddr, handler, hub.Shutdown) })
	if err := group.Wait(); err != nil && !errors.Is(err, context.Canceled) {
		return err
	}
	log.Info("realtime stopped")
	return nil
}

// Routes are /ws and the health endpoints. The WebSocket route stays outside otelhttp: a span per connection would
// last as long as the connection.
func Routes(wsHandler http.Handler, ready func(context.Context) error, log *slog.Logger) http.Handler {
	mux := http.NewServeMux()
	mux.Handle("GET /ws", wsHandler)
	health := http.NewServeMux()
	health.HandleFunc("GET /health/live", func(w http.ResponseWriter, _ *http.Request) { w.WriteHeader(http.StatusOK) })
	health.HandleFunc("GET /health/ready", func(w http.ResponseWriter, r *http.Request) {
		ctx, cancel := context.WithTimeout(r.Context(), 3*time.Second)
		defer cancel()
		if err := ready(ctx); err != nil {
			log.Debug("not ready", "error", err)
			http.Error(w, "not ready", http.StatusServiceUnavailable)
			return
		}
		w.WriteHeader(http.StatusOK)
	})
	mux.Handle("/health/", otelhttp.NewHandler(health, "realtime",
		otelhttp.WithSpanNameFormatter(func(_ string, r *http.Request) string { return r.Method + " " + r.URL.Path })))
	return mux
}

func envOr(name, fallback string) string {
	if v := os.Getenv(name); v != "" {
		return v
	}
	return fallback
}
