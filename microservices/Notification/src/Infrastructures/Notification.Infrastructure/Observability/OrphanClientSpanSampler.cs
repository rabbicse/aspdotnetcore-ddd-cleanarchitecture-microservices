using System.Diagnostics;
using OpenTelemetry.Trace;

namespace Notification.Infrastructure.Observability;

/// <summary>
/// Drops client spans that start a trace of their own (a database or HTTP call made outside any request, consumer or
/// relay span) and leaves every other decision to <paramref name="inner"/>, as KYC does. Without it the outbox relay's
/// and the inbox's polling queries would each produce a one-span trace every second.
/// </summary>
internal sealed class OrphanClientSpanSampler(Sampler inner) : Sampler
{
    private static readonly SamplingResult Drop = new(SamplingDecision.Drop);

    private readonly Sampler _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
        samplingParameters.Kind == ActivityKind.Client && samplingParameters.ParentContext.TraceId == default
            ? Drop
            : _inner.ShouldSample(samplingParameters);
}
