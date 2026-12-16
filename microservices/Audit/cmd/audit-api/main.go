// Command audit-api serves the audit trail read-only over HTTP.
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

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/api"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/telemetry"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/platform"
)

func main() {
	platform.RunHealthcheckIfAsked(envOr("AUDIT_HTTP_ADDR", ":8080"))

	log := platform.Logger("audit-api")
	if err := run(log); err != nil {
		log.Error("audit-api stopped", "error", err)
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

	shutdownTracing, err := telemetry.Setup(ctx, "audit-api")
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

	handler := api.NewHandler(application.NewQueries(store), store.Ready, log)
	return platform.Serve(ctx, log, cfg.HTTPAddr, otelhttp.NewHandler(handler, "audit-api",
		otelhttp.WithSpanNameFormatter(func(_ string, r *http.Request) string { return r.Method + " " + r.Pattern })))
}

func envOr(name, fallback string) string {
	if v := os.Getenv(name); v != "" {
		return v
	}
	return fallback
}
