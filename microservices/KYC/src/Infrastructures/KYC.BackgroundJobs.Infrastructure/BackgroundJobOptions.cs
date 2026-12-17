using System.ComponentModel.DataAnnotations;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>Settings of the background job system (configuration section <c>BackgroundJobs</c>).</summary>
public sealed class BackgroundJobOptions
{
    public const string SectionName = "BackgroundJobs";

    /// <summary>
    /// Runs workers in this process. When false, jobs can still be queued and read (another instance runs them).
    /// The in-process API tests turn it off.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Jobs this process runs at the same time.</summary>
    [Range(1, 256)]
    public int Concurrency { get; set; } = 4;

    /// <summary>
    /// How often an idle worker looks for due jobs when no notification arrives. New jobs normally wake workers at once
    /// through <c>LISTEN/NOTIFY</c>; the poll picks up retries whose backoff has elapsed and covers a lost connection.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a claimed job stays locked to its worker. The worker renews the lease while the job runs, so this only
    /// bounds how long a crashed worker's job waits before another worker takes it over.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Default number of attempts before a job fails for good (a job kind may declare its own).</summary>
    [Range(1, 100)]
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Base delay after the first failure; it doubles each attempt (with jitter) up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How often expired leases are recovered and old finished jobs purged.</summary>
    public TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long finished jobs (and their results) stay readable before they are deleted.</summary>
    public TimeSpan RetentionPeriod { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How long a job's idempotency key returns the job (24 hours, as for every other request); after that the key is
    /// cleared and may queue a new job. The job itself stays readable until <see cref="RetentionPeriod"/>.
    /// </summary>
    public TimeSpan IdempotencyKeyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Wait before reopening the notification connection after it fails.</summary>
    public TimeSpan ListenerReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    internal void Validate()
    {
        static void Positive(TimeSpan value, string name)
        {
            if (value <= TimeSpan.Zero)
            {
                throw new InvalidOperationException($"{SectionName}:{name} must be greater than zero.");
            }
        }

        Positive(PollInterval, nameof(PollInterval));
        Positive(LeaseDuration, nameof(LeaseDuration));
        Positive(InitialBackoff, nameof(InitialBackoff));
        Positive(MaxBackoff, nameof(MaxBackoff));
        Positive(MaintenanceInterval, nameof(MaintenanceInterval));
        Positive(RetentionPeriod, nameof(RetentionPeriod));
        Positive(IdempotencyKeyLifetime, nameof(IdempotencyKeyLifetime));
        Positive(ListenerReconnectDelay, nameof(ListenerReconnectDelay));
    }
}
