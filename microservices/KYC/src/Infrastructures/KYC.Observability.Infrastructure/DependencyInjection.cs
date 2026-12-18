using System.Reflection;
using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.Monitoring;
using KYC.Observability.Infrastructure.Monitoring;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Instrumentation.StackExchangeRedis;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using StackExchange.Redis;

namespace KYC.Observability.Infrastructure;

/// <summary>
/// OpenTelemetry for the KYC API: traces, metrics and logs, exported over OTLP to a collector. See docs/observability.md.
/// </summary>
public static class DependencyInjection
{
    /// <summary>Activity source of the MongoDB driver's command spans (MongoDB.Driver.Core.Extensions.DiagnosticSources).</summary>
    public const string MongoActivitySourceName = "MongoDB.Driver.Core.Extensions.DiagnosticSources";

    /// <summary>Activity source Npgsql emits its command spans on.</summary>
    public const string NpgsqlActivitySourceName = "Npgsql";

    /// <summary>Activity source of the background job workers (see KYC.BackgroundJobs.Infrastructure.JobsTelemetry).</summary>
    public const string BackgroundJobsActivitySourceName = "KYC.BackgroundJobs";

    /// <summary>Publish and process spans of Mehedi.EventBus (the outbox relay's sends and the worker's handling).</summary>
    public const string EventBusActivitySourceName = "Mehedi.EventBus";

    /// <summary>The outbox relay's meter (published, failed, dead-lettered, backlog and oldest pending age).</summary>
    public const string OutboxMeterName = "Mehedi.EventBus.Outbox";

    public const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string OtlpProtocolVariable = "OTEL_EXPORTER_OTLP_PROTOCOL";

    /// <summary>
    /// Registers KYC.Worker's stuck-onboarding metrics: <see cref="PendingCustomerMonitor"/> (gauges
    /// <c>kyc.customers.pending.*</c> on the <c>KYC</c> meter), counted every <c>Monitoring:PendingCustomers:Interval</c>
    /// unless <c>Monitoring:PendingCustomers:Enabled=false</c>. The monitor is a singleton either way, so tests can drive
    /// it by hand. Needs an <see cref="IPendingCustomerStatisticsReader"/> (the MongoDB read side registers one).
    /// </summary>
    public static IServiceCollection AddPendingCustomerMonitor(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PendingCustomerMonitoringOptions>()
            .Bind(configuration.GetSection(PendingCustomerMonitoringOptions.SectionName))
            .Validate(options => options.Interval > TimeSpan.Zero && options.StuckAfter > TimeSpan.Zero,
                "Monitoring:PendingCustomers:Interval and StuckAfter must be positive.")
            .ValidateOnStart();

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<PendingCustomerMonitor>();

        if (configuration.GetValue($"{PendingCustomerMonitoringOptions.SectionName}:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<PendingCustomerMonitor>());
        }

        return services;
    }

    /// <summary>Adds OpenTelemetry to the application (see <see cref="AddObservabilityServices"/>).</summary>
    public static TBuilder AddObservability<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddObservabilityServices(builder.Configuration, builder.Environment);
        return builder;
    }

    /// <summary>
    /// Registers OpenTelemetry tracing, metrics and logging with an OTLP exporter, and the KYC business metrics.
    /// With <c>Observability:Enabled=false</c> it registers nothing: no provider, no exporter, and the metrics port stays a no-op.
    /// </summary>
    public static IServiceCollection AddObservabilityServices(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var options = configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        if (!options.Enabled)
        {
            return services;
        }

        services.AddMetrics();
        services.RemoveAll<IKycMetrics>();
        services.AddSingleton<IKycMetrics, KycMetrics>();

        var (protocol, endpoint) = ResolveOtlpExporter(options, configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => ConfigureResource(resource, options, environment))
            .WithTracing(tracing => ConfigureTracing(tracing, options).AddRedisInstrumentation())
            .WithMetrics(metrics => ConfigureMetrics(metrics))
            .WithLogging(configureBuilder: null, logging =>
            {
                // Log records carry the trace and span id of the active span, so logs and traces correlate.
                logging.IncludeScopes = true;
                logging.IncludeFormattedMessage = true;
            })
            .UseOtlpExporter(protocol, endpoint);

        // The cache's Redis connection is created lazily by RedisCache; hand it to the Redis instrumentation when it is.
        services.AddOptions<RedisCacheOptions>().PostConfigure<IServiceProvider>(InstrumentRedisConnection);

        return services;
    }

    /// <summary>Resource attributes: <c>service.*</c>, <c>deployment.environment</c> and <c>host.name</c>.</summary>
    public static ResourceBuilder ConfigureResource(ResourceBuilder resource, ObservabilityOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        return resource
            .AddService(options.ServiceName, serviceVersion: ServiceVersion(), autoGenerateServiceInstanceId: true)
            .AddAttributes(new Dictionary<string, object>
            {
                ["deployment.environment.name"] = environment.EnvironmentName,
                ["deployment.environment"] = environment.EnvironmentName, // pre-1.27 semantic conventions name
                ["host.name"] = Environment.MachineName,
            });
    }

    /// <summary>The instrumentations, KYC's activity source and the sampler. No exporter: that is added once, for all signals.</summary>
    public static TracerProviderBuilder ConfigureTracing(TracerProviderBuilder tracing, ObservabilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(tracing);
        ArgumentNullException.ThrowIfNull(options);

        var ratio = Math.Clamp(options.Traces.SamplingRatio, 0, 1);
        Sampler sampler = new ParentBasedSampler(new TraceIdRatioBasedSampler(ratio));
        if (options.Traces.DropOrphanClientSpans)
        {
            sampler = new OrphanClientSpanSampler(sampler);
        }

        tracing
            .SetSampler(sampler)
            .AddSource(KycDiagnostics.ActivitySourceName)
            .AddSource(MongoActivitySourceName)
            .AddSource(BackgroundJobsActivitySourceName)
            .AddSource(EventBusActivitySourceName)
            .AddAspNetCoreInstrumentation(aspNetCore =>
            {
                // Probes hit the health endpoints every few seconds; their spans are noise.
                aspNetCore.Filter = context => !context.Request.Path.StartsWithSegments(new PathString("/health"));
                aspNetCore.RecordException = true;
            })
            .AddHttpClientInstrumentation()
            .AddEntityFrameworkCoreInstrumentation(efCore =>
            {
                if (!options.Traces.RecordSqlText)
                {
                    efCore.EnrichWithIDbCommand = (activity, _) => RemoveSqlText(activity);
                }
            });

        if (options.Traces.Npgsql)
        {
            tracing.AddSource(NpgsqlActivitySourceName);
        }

        return tracing;
    }

    /// <summary>ASP.NET Core, HttpClient and runtime metrics, and KYC's own meter.</summary>
    public static MeterProviderBuilder ConfigureMetrics(MeterProviderBuilder metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        return metrics
            .AddMeter(KycDiagnostics.MeterName)
            .AddMeter(OutboxMeterName)
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation();
    }

    /// <summary>
    /// The OTLP protocol and endpoint. The standard <c>OTEL_EXPORTER_OTLP_*</c> variables win over
    /// <c>Observability:Otlp:*</c>; without either: gRPC to <c>http://localhost:4317</c>.
    /// </summary>
    public static (OtlpExportProtocol Protocol, Uri Endpoint) ResolveOtlpExporter(ObservabilityOptions options, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);

        var protocolName = FirstNonEmpty(configuration[OtlpProtocolVariable], options.Otlp.Protocol) ?? "grpc";
        var protocol = protocolName.Trim().ToLowerInvariant() switch
        {
            "grpc" => OtlpExportProtocol.Grpc,
            "http/protobuf" => OtlpExportProtocol.HttpProtobuf,
            _ => throw new InvalidOperationException(
                $"OTLP protocol '{protocolName}' is not supported. Use 'grpc' or 'http/protobuf'."),
        };

        var endpoint = FirstNonEmpty(configuration[OtlpEndpointVariable], options.Otlp.Endpoint)
            ?? (protocol == OtlpExportProtocol.Grpc ? "http://localhost:4317" : "http://localhost:4318");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"The OTLP endpoint '{endpoint}' is not an absolute URI.");
        }

        return (protocol, uri);
    }

    /// <summary>Removes the SQL statement from an EF Core span (old and new semantic-convention attribute names).</summary>
    public static void RemoveSqlText(System.Diagnostics.Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        activity.SetTag("db.statement", null);
        activity.SetTag("db.query.text", null);
    }

    private static void InstrumentRedisConnection(RedisCacheOptions cacheOptions, IServiceProvider provider)
    {
        var inner = cacheOptions.ConnectionMultiplexerFactory;
        var configurationOptions = cacheOptions.ConfigurationOptions;
        var configurationString = cacheOptions.Configuration;

        cacheOptions.ConnectionMultiplexerFactory = async () =>
        {
            IConnectionMultiplexer connection;
            if (inner is not null)
            {
                connection = await inner();
            }
            else
            {
                // What RedisCache does without a factory: an unreachable server must not abort the connection.
                var redisOptions = configurationOptions?.Clone() ?? ConfigurationOptions.Parse(configurationString ?? string.Empty);
                redisOptions.AbortOnConnectFail = false;
                connection = await ConnectionMultiplexer.ConnectAsync(redisOptions);
            }

            provider.GetService<StackExchangeRedisInstrumentation>()?.AddConnection(connection);
            return connection;
        };
    }

    private static string ServiceVersion() =>
        (Assembly.GetEntryAssembly() ?? typeof(DependencyInjection).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
