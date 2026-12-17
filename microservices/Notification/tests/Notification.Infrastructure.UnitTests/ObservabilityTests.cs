using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Notification.Infrastructure.Observability;

namespace Notification.Infrastructure.UnitTests;

/// <summary>The OpenTelemetry setup the observability overlay turns on (off in Testing, so the host tests skip it).</summary>
public sealed class ObservabilityTests
{
    [Fact]
    public void Enabled_registers_tracing_and_metrics_and_builds()
    {
        using var host = BuildHost(enabled: true);

        Assert.NotNull(host.Services.GetService<TracerProvider>());
        Assert.NotNull(host.Services.GetService<MeterProvider>());
    }

    [Fact]
    public void Disabled_registers_nothing()
    {
        using var host = BuildHost(enabled: false);

        Assert.Null(host.Services.GetService<TracerProvider>());
    }

    [Fact]
    public void A_database_call_outside_any_span_starts_no_trace_but_one_inside_a_span_is_kept()
    {
        using var host = BuildHost(enabled: true);
        _ = host.Services.GetRequiredService<TracerProvider>();
        using var npgsql = new ActivitySource(ObservabilityExtensions.NpgsqlSourceName);
        using var own = new ActivitySource(ObservabilityExtensions.ActivitySourceName);

        using (var orphan = npgsql.StartActivity("SELECT", ActivityKind.Client))
        {
            Assert.False(orphan?.Recorded ?? false); // dropped: never exported
        }

        using var parent = own.StartActivity("work");
        Assert.NotNull(parent);
        using var child = npgsql.StartActivity("SELECT", ActivityKind.Client);
        Assert.NotNull(child);
        Assert.True(child.Recorded);
    }

    private static IHost BuildHost(bool enabled)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:Enabled"] = enabled ? "true" : "false",
            ["Observability:ServiceName"] = "notification-tests",
            // Nothing listens there: the exporter only fails (quietly) when it flushes.
            ["Observability:Otlp:Endpoint"] = "http://127.0.0.1:1",
        });
        builder.AddObservability();
        return builder.Build();
    }
}
