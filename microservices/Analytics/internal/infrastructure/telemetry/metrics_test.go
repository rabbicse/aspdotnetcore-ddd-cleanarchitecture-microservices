package telemetry

import (
	"context"
	"io"
	"log/slog"
	"testing"
	"time"

	sdkmetric "go.opentelemetry.io/otel/sdk/metric"
	"go.opentelemetry.io/otel/sdk/metric/metricdata"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

type fixedReader struct{ stats application.OnboardingStats }

func (f fixedReader) VerifiedWithoutWallet(context.Context, time.Time) (application.OnboardingStats, error) {
	return f.stats, nil
}

func TestTheOnboardingGaugesReportTheLatestCheck(t *testing.T) {
	now := time.Date(2026, 12, 18, 12, 0, 0, 0, time.UTC)
	oldest := now.Add(-20 * time.Minute)
	monitor := application.NewOnboardingMonitor(fixedReader{application.OnboardingStats{WithoutWallet: 3, OldestVerifiedOn: &oldest}},
		30*time.Second, 15*time.Minute, func() time.Time { return now }, slog.New(slog.NewTextHandler(io.Discard, nil)))
	reader := sdkmetric.NewManualReader()
	provider := sdkmetric.NewMeterProvider(sdkmetric.WithReader(reader))
	t.Cleanup(func() { _ = provider.Shutdown(context.Background()) })
	if err := RegisterOnboardingGauges(provider.Meter(MeterName), monitor); err != nil {
		t.Fatal(err)
	}

	before := collect(t, reader)
	if _, ok := before[WithoutWalletCountName]; ok {
		t.Fatal("a count before the first check")
	}
	if before[WithoutWalletThresholdName] != 900 {
		t.Fatalf("threshold = %v", before[WithoutWalletThresholdName])
	}

	if _, err := monitor.Refresh(context.Background()); err != nil {
		t.Fatal(err)
	}
	after := collect(t, reader)
	if after[WithoutWalletCountName] != 3 || after[WithoutWalletOldestAgeName] != 1200 {
		t.Fatalf("gauges = %v", after)
	}
}

func collect(t *testing.T, reader *sdkmetric.ManualReader) map[string]float64 {
	t.Helper()
	var rm metricdata.ResourceMetrics
	if err := reader.Collect(context.Background(), &rm); err != nil {
		t.Fatal(err)
	}
	out := map[string]float64{}
	for _, scope := range rm.ScopeMetrics {
		for _, m := range scope.Metrics {
			switch data := m.Data.(type) {
			case metricdata.Gauge[int64]:
				for _, p := range data.DataPoints {
					out[m.Name] = float64(p.Value)
				}
			case metricdata.Gauge[float64]:
				for _, p := range data.DataPoints {
					out[m.Name] = p.Value
				}
			}
		}
	}
	return out
}
