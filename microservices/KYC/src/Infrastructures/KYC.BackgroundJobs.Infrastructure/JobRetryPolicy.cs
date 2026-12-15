using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure.Persistence;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>Backoff between attempts and the classification of failures.</summary>
public static class JobRetryPolicy
{
    /// <summary>
    /// Exponential backoff with "equal jitter": the delay for <paramref name="attempt"/> (1-based) is
    /// <c>min(initial × 2^(attempt−1), max)</c>, of which the first half is fixed and the second half random.
    /// The jitter spreads retries of jobs that failed together (say, during a database outage) instead of sending them
    /// back in one wave; the fixed half keeps a retry from coming almost immediately.
    /// </summary>
    /// <param name="attempt">The attempt that just failed, starting at 1.</param>
    /// <param name="initial">Delay base after the first failure.</param>
    /// <param name="max">Upper bound of the delay.</param>
    /// <param name="jitter">A random number in [0, 1).</param>
    public static TimeSpan Backoff(int attempt, TimeSpan initial, TimeSpan max, double jitter)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(jitter, 0d);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(jitter, 1d);

        var exponential = initial.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 30));
        var capped = Math.Min(exponential, max.TotalMilliseconds);
        return TimeSpan.FromMilliseconds((capped / 2) + (capped / 2 * jitter));
    }

    /// <summary>
    /// Turns an exception that escaped a handler into an outcome. A payload that cannot be read is permanent; anything
    /// else is assumed transient (a dropped connection, a timeout) and retried. The stored error names only the
    /// exception type: exception messages can carry personal data, so they go to the logs, not to the job row.
    /// </summary>
    public static JobResult Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception is JobPayloadException
            ? JobResult.Permanent(exception.Message)
            : JobResult.Retry($"The attempt failed unexpectedly ({exception.GetType().Name}).");
    }

    /// <summary>Caps an error message at the stored length.</summary>
    public static string Truncate(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "The job failed.";
        }

        return error.Length <= JobLimits.ErrorMaxLength ? error : error[..(JobLimits.ErrorMaxLength - 1)] + "…";
    }
}
