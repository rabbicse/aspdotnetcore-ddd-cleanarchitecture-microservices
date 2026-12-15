namespace KYC.Observability.Infrastructure;

/// <summary>Settings of the OpenTelemetry setup (configuration section <c>Observability</c>).</summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    /// <summary>Collects and exports telemetry. Off in the <c>Testing</c> environment, so tests export nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The <c>service.name</c> resource attribute.</summary>
    public string ServiceName { get; set; } = "kyc-api";

    public OtlpSettings Otlp { get; set; } = new();

    public TraceSettings Traces { get; set; } = new();

    public sealed class OtlpSettings
    {
        /// <summary>
        /// The collector's address. <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> wins when set. Default: <c>http://localhost:4317</c>
        /// for gRPC, <c>http://localhost:4318</c> for HTTP.
        /// </summary>
        public string? Endpoint { get; set; }

        /// <summary><c>grpc</c> or <c>http/protobuf</c>. <c>OTEL_EXPORTER_OTLP_PROTOCOL</c> wins when set. Default: <c>grpc</c>.</summary>
        public string? Protocol { get; set; }
    }

    public sealed class TraceSettings
    {
        /// <summary>Share of new traces to keep, 0 to 1. Spans whose parent was sampled are always kept (parent-based).</summary>
        public double SamplingRatio { get; set; } = 1.0;

        /// <summary>
        /// Record the SQL of EF Core commands (<c>db.query.text</c>). Off by default: EF Core sends values as parameters,
        /// but the statement still reveals the schema and every query shape.
        /// </summary>
        public bool RecordSqlText { get; set; }

        /// <summary>
        /// Drop client spans (database, cache, HTTP) that have no parent: the outbox relay's polling and similar
        /// background chatter would otherwise produce a one-span trace every second.
        /// </summary>
        public bool DropOrphanClientSpans { get; set; } = true;

        /// <summary>
        /// Subscribe to Npgsql's built-in <c>Npgsql</c> activity source. EF Core instrumentation already traces the write
        /// store's commands, so this mostly adds the job store's raw SQL (claims, LISTEN) and is off by default.
        /// </summary>
        public bool Npgsql { get; set; }
    }
}
