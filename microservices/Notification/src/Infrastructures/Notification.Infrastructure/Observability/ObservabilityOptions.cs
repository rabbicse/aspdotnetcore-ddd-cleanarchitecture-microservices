namespace Notification.Infrastructure.Observability;

/// <summary>Settings of the OpenTelemetry setup (configuration section <c>Observability</c>), as in KYC.</summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    /// <summary>Collects and exports telemetry. Off in the <c>Testing</c> environment, so tests export nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The <c>service.name</c> resource attribute.</summary>
    public string ServiceName { get; set; } = "notification";

    public OtlpSettings Otlp { get; set; } = new();

    public TraceSettings Traces { get; set; } = new();

    public sealed class OtlpSettings
    {
        /// <summary>The collector's address. <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> wins when set.</summary>
        public string? Endpoint { get; set; }

        /// <summary><c>grpc</c> or <c>http/protobuf</c>. <c>OTEL_EXPORTER_OTLP_PROTOCOL</c> wins when set. Default: <c>grpc</c>.</summary>
        public string? Protocol { get; set; }
    }

    public sealed class TraceSettings
    {
        /// <summary>Share of new traces to keep, 0 to 1. Spans whose parent was sampled are always kept (parent-based).</summary>
        public double SamplingRatio { get; set; } = 1.0;
    }
}
