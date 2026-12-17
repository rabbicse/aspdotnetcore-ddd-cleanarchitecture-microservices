using KYC.BackgroundJobs.Infrastructure.Persistence;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>A job to insert.</summary>
internal sealed record NewJob(
    Guid Id,
    string Kind,
    string PayloadJson,
    int MaxAttempts,
    string? IdempotencyKey,
    string? TraceParent,
    string Owner = "",
    string? RequestHash = null);

/// <summary>What an enqueue did: queued a new job, found the job queued earlier with the key, or refused the key.</summary>
internal enum EnqueueOutcome
{
    Created,
    Existing,
    KeyReused,
}

/// <summary>
/// The job table's operations. Every state change after a claim is fenced by the worker id <b>and</b> the attempt
/// number, so a worker whose lease expired (and whose job was taken over) can no longer change the job.
/// </summary>
internal interface IJobStore
{
    /// <summary>
    /// Inserts the job and notifies idle workers. With an idempotency key already stored for the kind and owner, returns
    /// that job instead (<see cref="EnqueueOutcome.Existing"/>), or <see cref="EnqueueOutcome.KeyReused"/> when it was
    /// queued for another request (another <see cref="NewJob.RequestHash"/>).
    /// </summary>
    Task<(Guid Id, EnqueueOutcome Outcome)> EnqueueAsync(NewJob job, CancellationToken cancellationToken);

    /// <summary>Clears the idempotency key of jobs queued more than <paramref name="lifetime"/> ago; returns how many.</summary>
    Task<int> ExpireIdempotencyKeysAsync(TimeSpan lifetime, CancellationToken cancellationToken);

    Task<JobRecord?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Atomically claims up to <paramref name="maxJobs"/> due jobs for <paramref name="workerId"/> and counts an attempt on each.</summary>
    Task<IReadOnlyList<JobRecord>> ClaimAsync(string workerId, int maxJobs, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>Extends the lease of a running job. False when the worker no longer owns it.</summary>
    Task<bool> RenewLeaseAsync(Guid id, string workerId, int attempt, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>Marks the job succeeded. False when the worker no longer owns it.</summary>
    Task<bool> CompleteAsync(Guid id, string workerId, int attempt, string? resultJson, CancellationToken cancellationToken);

    /// <summary>
    /// Records a failed attempt. With <paramref name="retryAfter"/> the job is queued again after that delay, unless it has
    /// used up its attempts; without it (a permanent failure) the job fails now. Returns the new status, or null when
    /// the worker no longer owns the job.
    /// </summary>
    Task<string?> FailAsync(Guid id, string workerId, int attempt, string error, TimeSpan? retryAfter, CancellationToken cancellationToken);

    /// <summary>Gives a job back unfinished (the worker is shutting down); the attempt is not counted.</summary>
    Task<bool> ReleaseAsync(Guid id, string workerId, int attempt, CancellationToken cancellationToken);

    /// <summary>Re-queues (or fails, when out of attempts) running jobs whose lease expired. Returns how many were re-queued.</summary>
    Task<int> RecoverExpiredLeasesAsync(CancellationToken cancellationToken);

    /// <summary>Deletes jobs that finished longer than <paramref name="retention"/> ago. Returns how many.</summary>
    Task<int> PurgeFinishedAsync(TimeSpan retention, CancellationToken cancellationToken);
}
