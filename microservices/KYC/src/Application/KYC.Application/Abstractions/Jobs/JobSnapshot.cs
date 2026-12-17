using System.Text.Json;

namespace KYC.Application.Abstractions.Jobs;

/// <summary>The lifecycle of a background job.</summary>
public enum JobStatus
{
    /// <summary>Waiting for a worker (new, or waiting for its next attempt after a retryable failure).</summary>
    Queued,

    /// <summary>A worker holds the job's lease and is running it.</summary>
    Running,

    /// <summary>Finished successfully. Terminal.</summary>
    Succeeded,

    /// <summary>Failed permanently, or used up its attempts. Terminal.</summary>
    Failed,

    /// <summary>Cancelled before it ran. Terminal.</summary>
    Cancelled
}

/// <summary>A read-only view of a stored job.</summary>
/// <remarks><see cref="Owner"/> is the user who queued it (a token's <c>sub</c>), or null when nobody did.</remarks>
public sealed record JobSnapshot(
    JobId Id,
    string Kind,
    JobStatus Status,
    int Attempts,
    int MaxAttempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset NextAttemptAt,
    string? Error,
    JsonElement? Result,
    string? Owner = null);
