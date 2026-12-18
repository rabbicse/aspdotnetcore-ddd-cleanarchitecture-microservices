package telemetry

import (
	"context"
	"os"
	"time"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/exporters/otlp/otlpmetric/otlpmetricgrpc"
	"go.opentelemetry.io/otel/metric"
	sdkmetric "go.opentelemetry.io/otel/sdk/metric"
	"go.opentelemetry.io/otel/sdk/resource"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

// MeterName is the meter of the analytics services' own metrics.
const MeterName = "Analytics"

// The onboarding gauges (Prometheus, through the collector: analytics_onboarding_verified_without_wallet_count,
// ..._oldest_age_seconds, ..._threshold_seconds). Alert VerifiedCustomersWithoutWallet,
// devops/observability/alerts/analytics.rules.yml.
const (
	WithoutWalletCountName     = "analytics.onboarding.verified_without_wallet.count"
	WithoutWalletOldestAgeName = "analytics.onboarding.verified_without_wallet.oldest.age"
	WithoutWalletThresholdName = "analytics.onboarding.verified_without_wallet.threshold"
)

// SetupMetrics installs, when OTEL_EXPORTER_OTLP_ENDPOINT (or ..._METRICS_ENDPOINT) is set, a meter provider that
// exports over OTLP/gRPC every exportInterval (the exporter reads the standard OTEL_* variables). Without an
// endpoint the global provider stays the no-op one. The returned function flushes and stops the provider.
func SetupMetrics(ctx context.Context, serviceName string, exportInterval time.Duration) (func(context.Context) error, error) {
	if os.Getenv("OTEL_EXPORTER_OTLP_ENDPOINT") == "" && os.Getenv("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT") == "" {
		return func(context.Context) error { return nil }, nil
	}

	exporter, err := otlpmetricgrpc.New(ctx)
	if err != nil {
		return nil, err
	}
	res, err := resource.New(ctx,
		resource.WithAttributes(attribute.String("service.name", serviceName)),
		resource.WithFromEnv(),
		resource.WithTelemetrySDK(),
	)
	if err != nil {
		return nil, err
	}

	provider := sdkmetric.NewMeterProvider(
		sdkmetric.WithReader(sdkmetric.NewPeriodicReader(exporter, sdkmetric.WithInterval(exportInterval))),
		sdkmetric.WithResource(res),
	)
	otel.SetMeterProvider(provider)
	return provider.Shutdown, nil
}

// RegisterOnboardingGauges reports monitor's latest check on meter. The callback never queries ClickHouse: it reads
// the monitor's last answer, and reports nothing for the counts when that is missing or stale.
func RegisterOnboardingGauges(meter metric.Meter, monitor *application.OnboardingMonitor) error {
	count, err := meter.Int64ObservableGauge(WithoutWalletCountName, metric.WithUnit("{customer}"),
		metric.WithDescription("Customers KYC verified longer ago than the threshold for whom no wallet was opened."))
	if err != nil {
		return err
	}
	age, err := meter.Float64ObservableGauge(WithoutWalletOldestAgeName, metric.WithUnit("s"),
		metric.WithDescription("How long the longest-waiting of them has been verified (0 without any)."))
	if err != nil {
		return err
	}
	threshold, err := meter.Float64ObservableGauge(WithoutWalletThresholdName, metric.WithUnit("s"),
		metric.WithDescription("ANALYTICS_ONBOARDING_STUCK_AFTER."))
	if err != nil {
		return err
	}

	_, err = meter.RegisterCallback(func(_ context.Context, o metric.Observer) error {
		o.ObserveFloat64(threshold, monitor.StuckAfter().Seconds())
		if stats, ok := monitor.Current(); ok {
			o.ObserveInt64(count, int64(stats.WithoutWallet)) //nolint:gosec // a count of customers fits
			o.ObserveFloat64(age, monitor.OldestAge(stats).Seconds())
		}
		return nil
	}, count, age, threshold)
	return err
}
