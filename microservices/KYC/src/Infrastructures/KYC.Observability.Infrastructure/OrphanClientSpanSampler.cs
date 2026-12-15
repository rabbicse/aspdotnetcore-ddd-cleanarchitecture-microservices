using System.Diagnostics;
using OpenTelemetry.Trace;

namespace KYC.Observability.Infrastructure;

/// <summary>
/// Drops client spans that start a trace of their own (a database, cache or HTTP call made outside any request, job or
/// relay span) and leaves every other decision to <paramref name="inner"/>. Without it the outbox relay's polling
/// query alone would produce a one-span trace every second.
/// </summary>
public sealed class OrphanClientSpanSampler(Sampler inner) : Sampler
{
    private static readonly SamplingResult Drop = new(SamplingDecision.Drop);

    private readonly Sampler _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
        samplingParameters.Kind == ActivityKind.Client && samplingParameters.ParentContext.TraceId == default
            ? Drop
            : _inner.ShouldSample(samplingParameters);
}
