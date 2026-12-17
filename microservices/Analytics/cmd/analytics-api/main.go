// Command analytics-api serves the wallet system's business analytics read-only over HTTP.
package main

import (
	"context"
	"log/slog"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/api"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/telemetry"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/platform"
)

func main() {
	platform.RunHealthcheckIfAsked(envOr("ANALYTICS_HTTP_ADDR", ":8080"))

	log := platform.Logger("analytics-api")
	if err := run(log); err != nil {
		log.Error("analytics-api stopped", "error", err)
		os.Exit(1)
	}
}

func run(log *slog.Logger) error {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	cfg, err := config.LoadAPI()
	if err != nil {
		return err
	}

	shutdownTracing, err := telemetry.Setup(ctx, "analytics-api")
	if err != nil {
		return err
	}
	defer func() {
		flushCtx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		_ = shutdownTracing(flushCtx)
	}()

	var store *clickhouse.Store
	if err := platform.Retry(ctx, log, "connecting to clickhouse", func(ctx context.Context) error {
		s, err := clickhouse.Open(ctx, clickhouse.Options(cfg.ClickHouse))
		store = s
		return err
	}); err != nil {
		return err
	}
	defer store.Close()

	var guard api.Middleware
	if cfg.Auth.Enabled {
		guard = api.NewAuthenticator(api.AuthOptions{
			Authority:  cfg.Auth.Authority,
			Issuer:     cfg.Auth.Issuer,
			Audiences:  cfg.Auth.Audiences,
			ClockSkew:  cfg.Auth.ClockSkew,
			Permission: api.Permission,
		}, log).Middleware
		log.Info("token verification on", "authority", cfg.Auth.Authority, "permission", api.Permission)
	}

	handler := api.NewHandler(application.NewQueries(store, time.Now), store.Ready, guard, log)
	return platform.Serve(ctx, log, cfg.HTTPAddr, otelhttp.NewHandler(handler, "analytics-api",
		otelhttp.WithSpanNameFormatter(func(_ string, r *http.Request) string { return r.Method + " " + r.Pattern })))
}

func envOr(name, fallback string) string {
	if v := os.Getenv(name); v != "" {
		return v
	}
	return fallback
}
