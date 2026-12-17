using KYC.Application.Abstractions.Jobs;

namespace KYC.BackgroundJobs.Infrastructure.Persistence;

/// <summary>A row of <c>jobs.jobs</c>. All timestamps come from the database clock (<c>now()</c>).</summary>
public sealed class JobRecord
{
    /// <summary>Version 7 GUID: time-ordered, so inserts append to the primary key index.</summary>
    public Guid Id { get; set; }

    /// <summary>The stored job kind (see <see cref="JobKindAttribute"/>); maps to the payload type and handler.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The payload as JSON (<c>jsonb</c>). Cleared to <c>{}</c> once the job succeeds.</summary>
    public string Payload { get; set; } = "{}";

    public JobStatus Status { get; set; }

    /// <summary>Attempts started so far, counted when a worker claims the job.</summary>
    public int Attempts { get; set; }

    public int MaxAttempts { get; set; }

    /// <summary>The earliest time a worker may claim the job.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>The worker holding the lease while <see cref="Status"/> is Running.</summary>
    public string? LockedBy { get; set; }

    /// <summary>When the lease ends; after that the job is recovered and retried.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>Optional client key; unique per kind and <see cref="Owner"/>.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>
    /// SHA-256 (hex) of the request that queued the job with <see cref="IdempotencyKey"/>: a later enqueue with the same
    /// key but another payload is refused instead of returning this job. Null without a key (and for older jobs).
    /// </summary>
    public string? RequestHash { get; set; }

    /// <summary>The user who queued the job (a token's <c>sub</c>); empty when nobody did (auth off, the service itself).</summary>
    public string Owner { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the first attempt started.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Why the last attempt failed; written for API callers, no personal data or stack traces.</summary>
    public string? Error { get; set; }

    /// <summary>The handler's small result as JSON (<c>jsonb</c>).</summary>
    public string? ResultJson { get; set; }

    /// <summary>W3C <c>traceparent</c> of the request that queued the job, so the run can join its trace.</summary>
    public string? TraceParent { get; set; }

    public JobSnapshot ToSnapshot() => new(
        new JobId(Id),
        Kind,
        Status,
        Attempts,
        MaxAttempts,
        CreatedAt,
        StartedAt,
        FinishedAt,
        NextAttemptAt,
        Error,
        ResultJson is null ? null : System.Text.Json.JsonDocument.Parse(ResultJson).RootElement.Clone(),
        Owner.Length == 0 ? null : Owner);
}
