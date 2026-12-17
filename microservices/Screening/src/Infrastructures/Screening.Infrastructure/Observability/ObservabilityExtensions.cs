using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Screening.Infrastructure.Observability;

/// <summary>
/// OpenTelemetry for the Screening hosts: traces, metrics and logs exported over OTLP, the same way as KYC
/// (KYC.Observability.Infrastructure), minus the stores this service does not use yet.
/// </summary>
public static class ObservabilityExtensions
{
    /// <summary>Activity source of Screening's own spans.</summary>
    public const string ActivitySourceName = "Screening";

    /// <summary>Meter of Screening's own metrics.</summary>
    public const string MeterName = "Screening";

    /// <summary>Publish and process spans of Mehedi.EventBus (outbox relay sends and consumer handling).</summary>
    public const string EventBusActivitySourceName = "Mehedi.EventBus";

    /// <summary>Command spans and connection-pool metrics Npgsql emits on its own (no extra package).</summary>
    public const string NpgsqlSourceName = "Npgsql";

    /// <summary>The outbox relay's meter (published, failed, dead-lettered, backlog and oldest pending age).</summary>
    public const string OutboxMeterName = "Mehedi.EventBus.Outbox";

    /// <summary>Request spans of the Elasticsearch client (Elastic.Transport): the sanctions index and its CDC sync.</summary>
    public const string ElasticsearchActivitySourceName = "Elastic.Transport";

    public const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string OtlpProtocolVariable = "OTEL_EXPORTER_OTLP_PROTOCOL";

    /// <summary>
    /// Registers OpenTelemetry tracing, metrics and logging with an OTLP exporter.
    /// With <c>Observability:Enabled=false</c> it registers nothing.
    /// </summary>
    public static TBuilder AddObservability<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = builder.Configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>()
            ?? new ObservabilityOptions();
        if (!options.Enabled)
        {
            return builder;
        }

        var (protocol, endpoint) = ResolveOtlpExporter(options, builder.Configuration);
        var environmentName = builder.Environment.EnvironmentName;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(options.ServiceName, serviceVersion: ServiceVersion(), autoGenerateServiceInstanceId: true)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment.name"] = environmentName,
                    ["host.name"] = Environment.MachineName,
                }))
            .WithTracing(tracing => tracing
                // Npgsql's polling queries (outbox relay, processor claims) start no trace of their own.
                .SetSampler(new OrphanClientSpanSampler(
                    new ParentBasedSampler(new TraceIdRatioBasedSampler(Math.Clamp(options.Traces.SamplingRatio, 0, 1)))))
                .AddSource(ActivitySourceName)
                .AddSource(EventBusActivitySourceName)
                .AddSource(NpgsqlSourceName)
                .AddSource(ElasticsearchActivitySourceName)
                .AddAspNetCoreInstrumentation(aspNetCore =>
                {
                    // Probes hit the health endpoints every few seconds; their spans are noise.
                    aspNetCore.Filter = context => !context.Request.Path.StartsWithSegments(new PathString("/health"));
                    aspNetCore.RecordException = true;
                })
                .AddHttpClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddMeter(MeterName)
                .AddMeter(NpgsqlSourceName)
                .AddMeter(OutboxMeterName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithLogging(configureBuilder: null, logging =>
            {
                // Log records carry the trace and span id of the active span, so logs and traces correlate.
                logging.IncludeScopes = true;
                logging.IncludeFormattedMessage = true;
            })
            .UseOtlpExporter(protocol, endpoint);

        return builder;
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
        var protocol = protocolName.Trim().ToUpperInvariant() switch
        {
            "GRPC" => OtlpExportProtocol.Grpc,
            "HTTP/PROTOBUF" => OtlpExportProtocol.HttpProtobuf,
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

    private static string ServiceVersion() =>
        (Assembly.GetEntryAssembly() ?? typeof(ObservabilityExtensions).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
