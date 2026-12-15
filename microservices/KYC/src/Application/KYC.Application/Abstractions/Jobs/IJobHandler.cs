namespace KYC.Application.Abstractions.Jobs;

/// <summary>
/// Runs one kind of background job. Resolved from a fresh DI scope for every attempt.
/// </summary>
/// <remarks>
/// Return <see cref="JobResult.Succeeded"/>, <see cref="JobResult.Permanent"/> (the job can never succeed, for example
/// invalid input) or <see cref="JobResult.Retry"/> (try again later). An exception that escapes the handler counts as
/// a retryable failure. Handlers must be idempotent: a job can run more than once if a worker dies after the work
/// was done but before the job was marked finished.
/// </remarks>
public interface IJobHandler<in TPayload>
{
    Task<JobResult> HandleAsync(TPayload payload, JobContext context, CancellationToken cancellationToken);
}

/// <summary>What the worker knows about the attempt being run.</summary>
public sealed record JobContext(JobId JobId, int Attempt, int MaxAttempts);

/// <summary>How an attempt ended.</summary>
public enum JobOutcome
{
    Succeeded,

    /// <summary>The job can never succeed; it fails now without further attempts.</summary>
    PermanentFailure,

    /// <summary>The attempt failed for a reason that may go away; the job is retried with backoff.</summary>
    RetryableFailure
}

/// <summary>The result of one job attempt.</summary>
public sealed record JobResult
{
    private JobResult(JobOutcome outcome, object? value, string? error)
    {
        Outcome = outcome;
        Value = value;
        Error = error;
    }

    public JobOutcome Outcome { get; }

    /// <summary>A small result stored with the job as JSON (for example the id of what was created).</summary>
    public object? Value { get; }

    /// <summary>
    /// Why the attempt failed. It is stored and returned to API callers, so it must be written for them and must not
    /// contain personal data.
    /// </summary>
    public string? Error { get; }

    public static JobResult Succeeded(object? value = null) => new(JobOutcome.Succeeded, value, null);

    public static JobResult Permanent(string error) => new(JobOutcome.PermanentFailure, null, error);

    public static JobResult Retry(string error) => new(JobOutcome.RetryableFailure, null, error);
}
