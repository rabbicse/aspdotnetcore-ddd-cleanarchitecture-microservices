// Command audit-consumer reads integration events from Kafka and appends them to the audit trail in ClickHouse.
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

	"golang.org/x/sync/errgroup"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/api"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/telemetry"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/platform"
)

func main() {
	platform.RunHealthcheckIfAsked(envOr("AUDIT_HEALTH_ADDR", ":8081"))

	log := platform.Logger("audit-consumer")
	if err := run(log); err != nil {
		log.Error("audit-consumer stopped", "error", err)
		os.Exit(1)
	}
}

func run(log *slog.Logger) error {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	cfg, err := config.LoadConsumer()
	if err != nil {
		return err
	}

	shutdownTracing, err := telemetry.Setup(ctx, "audit-consumer")
	if err != nil {
		return err
	}
	defer flush(shutdownTracing)

	var store *clickhouse.Store
	if err := platform.Retry(ctx, log, "connecting to clickhouse", func(ctx context.Context) error {
		s, err := clickhouse.Open(ctx, clickhouse.Options(cfg.ClickHouse))
		store = s
		return err
	}); err != nil {
		return err
	}
	defer store.Close()

	// "audit-consumer migrate" creates the schema and exits (compose's one-shot audit-migrate, before the
	// replicas start); otherwise the consumer creates it itself unless AUDIT_MIGRATE_ON_START=false.
	migrateOnly := len(os.Args) > 1 && os.Args[1] == "migrate"
	if migrateOnly || cfg.MigrateOnStart {
		if err := store.Migrate(ctx); err != nil {
			return err
		}
	}
	if migrateOnly {
		log.Info("schema migrated")
		return nil
	}

	consumer, err := kafka.NewConsumer(kafka.Options(cfg.Kafka), application.NewRecorder(store, time.Now), log)
	if err != nil {
		return err
	}
	defer consumer.Close()

	if err := platform.Retry(ctx, log, "creating the dead-letter topic", consumer.EnsureDeadLetterTopic); err != nil {
		return err
	}

	health := http.NewServeMux()
	health.Handle("GET /health/live", http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))
	health.Handle("GET /health/ready", api.ReadyHandler(store.Ready, log))

	group, ctx := errgroup.WithContext(ctx)
	group.Go(func() error { return consumer.Run(ctx) })
	group.Go(func() error { return platform.Serve(ctx, log, cfg.HealthAddr, health) })

	if err := group.Wait(); err != nil && !errors.Is(err, context.Canceled) {
		return err
	}
	log.Info("audit-consumer stopped")
	return nil
}

func flush(shutdown func(context.Context) error) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	_ = shutdown(ctx)
}

func envOr(name, fallback string) string {
	if v := os.Getenv(name); v != "" {
		return v
	}
	return fallback
}
