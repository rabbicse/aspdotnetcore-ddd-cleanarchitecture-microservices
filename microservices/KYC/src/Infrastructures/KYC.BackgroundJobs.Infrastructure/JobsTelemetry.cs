using System.Diagnostics;
using KYC.BackgroundJobs.Infrastructure.Persistence;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>
/// Tracing for job runs. Each attempt is a <see cref="ActivityKind.Consumer"/> span whose parent is the request that
/// queued the job (its stored W3C <c>traceparent</c>), so a trace shows the HTTP call and the work it caused.
/// Add <see cref="ActivitySourceName"/> to the tracer provider to export these spans.
/// </summary>
public static class JobsTelemetry
{
    public const string ActivitySourceName = "KYC.BackgroundJobs";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    internal static Activity? StartRun(JobRecord job)
    {
        ActivityContext.TryParse(job.TraceParent, null, out var parent);

        var activity = Source.StartActivity($"job {job.Kind}", ActivityKind.Consumer, parent);
        activity?.SetTag("job.id", job.Id);
        activity?.SetTag("job.kind", job.Kind);
        activity?.SetTag("job.attempt", job.Attempts);
        return activity;
    }
}
