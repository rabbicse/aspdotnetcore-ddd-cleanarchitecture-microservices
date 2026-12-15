using System.Diagnostics;
using System.Diagnostics.Metrics;
using KYC.Application.Abstractions;
using KYC.Observability.Infrastructure;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using DependencyInjection = KYC.Observability.Infrastructure.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace KYC.Infrastructure.UnitTests.Observability;

public class ObservabilityTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => setting.Value))
            .Build();

    private static IHostEnvironment Environment(string name = "Testing")
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(name);
        return environment;
    }

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IKycMetrics>(NullKycMetrics.Instance); // what AddApplications registers
        return services;
    }

    [Fact]
    public void Disabled_registers_nothing_that_collects_or_exports()
    {
        var services = Services();

        services.AddObservabilityServices(Config(("Observability:Enabled", "false")), Environment());

        Assert.DoesNotContain(services, d =>
            (d.ServiceType.Namespace ?? string.Empty).StartsWith("OpenTelemetry", StringComparison.Ordinal)
            || (d.ImplementationType?.Namespace ?? string.Empty).StartsWith("OpenTelemetry", StringComparison.Ordinal));

        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<TracerProvider>());
        Assert.Null(provider.GetService<MeterProvider>());
        Assert.DoesNotContain(provider.GetServices<ILoggerProvider>(), p => p.GetType().Namespace!.StartsWith("OpenTelemetry", StringComparison.Ordinal));
        Assert.Same(NullKycMetrics.Instance, provider.GetRequiredService<IKycMetrics>());
    }

    [Fact]
    public void Enabled_registers_the_providers_and_the_business_metrics()
    {
        var services = Services();

        // Unreachable collector: nothing is exported during the test, and nothing waits for it.
        services.AddObservabilityServices(Config(("Observability:Otlp:Endpoint", "http://127.0.0.1:9")), Environment());

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<TracerProvider>());
        Assert.NotNull(provider.GetService<MeterProvider>());
        Assert.Contains(provider.GetServices<ILoggerProvider>(), p => p.GetType().Namespace!.StartsWith("OpenTelemetry", StringComparison.Ordinal));
        Assert.IsType<KycMetrics>(provider.GetRequiredService<IKycMetrics>());
    }

    [Fact]
    public void Enabled_hands_the_cache_connection_to_the_redis_instrumentation()
    {
        var services = Services();
        var config = Config(("ConnectionStrings:CacheConnection", "localhost:1"), ("Observability:Otlp:Endpoint", "http://127.0.0.1:9"));
        KYC.Cache.DistCache.Infrastructure.DependencyInjection.AddDistCacheInfrastructureServices(services, config);

        services.AddObservabilityServices(config, Environment());

        using var provider = services.BuildServiceProvider();
        var cacheOptions = provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value;
        Assert.NotNull(cacheOptions.ConnectionMultiplexerFactory);
        Assert.Equal("localhost:1", cacheOptions.Configuration);
    }

    [Theory]
    [InlineData(null, null, null, null, OtlpExportProtocol.Grpc, "http://localhost:4317/")]
    [InlineData(null, "http/protobuf", null, null, OtlpExportProtocol.HttpProtobuf, "http://localhost:4318/")]
    [InlineData("http://otel-collector:4317", "grpc", null, null, OtlpExportProtocol.Grpc, "http://otel-collector:4317/")]
    [InlineData("http://otel-collector:4317", "grpc", "http://from-env:4318", "http/protobuf", OtlpExportProtocol.HttpProtobuf, "http://from-env:4318/")]
    public void The_standard_otlp_variables_win_over_the_observability_section(
        string? endpoint, string? protocol, string? envEndpoint, string? envProtocol, OtlpExportProtocol expectedProtocol, string expectedEndpoint)
    {
        var config = Config(
            ("Observability:Otlp:Endpoint", endpoint), ("Observability:Otlp:Protocol", protocol),
            (DependencyInjection.OtlpEndpointVariable, envEndpoint), (DependencyInjection.OtlpProtocolVariable, envProtocol));
        var options = config.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();

        var (actualProtocol, actualEndpoint) = DependencyInjection.ResolveOtlpExporter(options, config);

        Assert.Equal(expectedProtocol, actualProtocol);
        Assert.Equal(expectedEndpoint, actualEndpoint.ToString());
    }

    [Fact]
    public void An_unknown_otlp_protocol_fails_fast()
    {
        var error = Assert.Throws<InvalidOperationException>(() => DependencyInjection.ResolveOtlpExporter(
            new ObservabilityOptions { Otlp = { Protocol = "carrier-pigeon" } }, Config()));

        Assert.Contains("carrier-pigeon", error.Message);
    }

    [Fact]
    public void Orphan_client_spans_are_dropped_and_everything_else_is_left_to_the_inner_sampler()
    {
        var sampler = new OrphanClientSpanSampler(new AlwaysOnSampler());
        var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);

        SamplingDecision Decide(ActivityContext parentContext, ActivityKind kind) =>
            sampler.ShouldSample(new SamplingParameters(parentContext, ActivityTraceId.CreateRandom(), "span", kind)).Decision;

        Assert.Equal(SamplingDecision.Drop, Decide(default, ActivityKind.Client));
        Assert.Equal(SamplingDecision.RecordAndSample, Decide(parent, ActivityKind.Client));
        Assert.Equal(SamplingDecision.RecordAndSample, Decide(default, ActivityKind.Server));
        Assert.Equal(SamplingDecision.RecordAndSample, Decide(default, ActivityKind.Producer));
    }

    [Fact]
    public void The_lifecycle_counters_are_recorded_on_the_KYC_meter()
    {
        var services = new ServiceCollection().AddMetrics();
        using var provider = services.BuildServiceProvider();
        var metrics = new KycMetrics(provider.GetRequiredService<IMeterFactory>());
        var counts = new Dictionary<string, long>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == KycDiagnostics.MeterName && instrument.Meter.Scope == provider.GetRequiredService<IMeterFactory>())
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            counts[instrument.Name] = counts.GetValueOrDefault(instrument.Name) + value);
        listener.Start();

        metrics.CustomerRegistered();
        metrics.CustomerRegistered();
        metrics.CustomerVerified();
        metrics.CustomerRejected();

        Assert.Equal(2, counts["kyc.customers.registered"]);
        Assert.Equal(1, counts["kyc.customers.verified"]);
        Assert.Equal(1, counts["kyc.customers.rejected"]);
    }

    private sealed class Thing
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    private sealed class ThingContext(DbContextOptions<ThingContext> options) : DbContext(options)
    {
        public DbSet<Thing> Things => Set<Thing>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ef_core_spans_carry_sql_text_only_when_asked(bool recordSqlText)
    {
        var spans = new List<Activity>();
        using var root = new ActivitySource("test.ef-root." + recordSqlText);
        using var tracing = ObservabilityTracing(recordSqlText, root.Name, spans);

        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new ThingContext(new DbContextOptionsBuilder<ThingContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();

        using (root.StartActivity("request", ActivityKind.Server))
        {
            await context.Things.Where(t => t.Name == "secret").ToListAsync();
        }

        tracing.ForceFlush();
        var span = Assert.Single(spans, s => s.Kind == ActivityKind.Client && s.TraceId == spans.Single(r => r.DisplayName == "request").TraceId);
        var text = span.GetTagItem("db.query.text") ?? span.GetTagItem("db.statement");
        if (recordSqlText)
        {
            Assert.Contains("SELECT", Assert.IsType<string>(text), StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Null(text);
        }
    }

    [Fact]
    public async Task Ef_core_commands_outside_any_trace_are_not_recorded()
    {
        var spans = new List<Activity>();
        using var tracing = ObservabilityTracing(recordSqlText: false, rootSource: "unused", spans);

        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new ThingContext(new DbContextOptionsBuilder<ThingContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        await context.Things.ToListAsync(); // like the outbox relay's polling query

        tracing.ForceFlush();
        Assert.DoesNotContain(spans, s => s.Kind == ActivityKind.Client);
    }

    private static TracerProvider ObservabilityTracing(bool recordSqlText, string rootSource, List<Activity> spans)
    {
        var builder = Sdk.CreateTracerProviderBuilder().AddSource(rootSource);
        DependencyInjection.ConfigureTracing(builder, new ObservabilityOptions { Traces = { RecordSqlText = recordSqlText } });
        return builder.AddProcessor(new CollectingProcessor(spans)).Build()!;
    }

    private sealed class CollectingProcessor(List<Activity> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            if (data.Recorded)
            {
                lock (spans)
                {
                    spans.Add(data);
                }
            }
        }
    }
}
