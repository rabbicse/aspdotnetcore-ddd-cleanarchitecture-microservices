namespace KYC.Application.Abstractions.Jobs;

/// <summary>Identifies a background job.</summary>
public readonly record struct JobId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

/// <summary>What <see cref="IJobScheduler.EnqueueAsync{TPayload}"/> did.</summary>
public enum JobEnqueueOutcome
{
    /// <summary>A new job was queued.</summary>
    Created,

    /// <summary>The idempotency key was already stored with the same payload: the earlier job, nothing queued.</summary>
    Existing,

    /// <summary>The idempotency key was already stored with another payload: <see cref="JobEnqueueResult.Id"/> is that job; nothing queued.</summary>
    KeyReused,
}

/// <summary>The job an enqueue queued or found, and which of the two it was.</summary>
public readonly record struct JobEnqueueResult(JobId Id, JobEnqueueOutcome Outcome);

/// <summary>
/// Queues work to run later on a background worker. The payload is stored as plain JSON under the job kind its type
/// declares with <see cref="JobKindAttribute"/>; no .NET type names are stored, so a stored job can never choose which
/// type the worker instantiates.
/// </summary>
public interface IJobScheduler
{
    /// <summary>
    /// Stores a job for <paramref name="payload"/> and wakes a worker. A handler for <typeparamref name="TPayload"/>
    /// must be registered with <see cref="JobServiceCollectionExtensions.AddJobHandler{TPayload, THandler}"/>.
    /// </summary>
    /// <param name="payload">The job's input.</param>
    /// <param name="idempotencyKey">
    /// Optional client-chosen key, unique per job kind and owner, kept for 24 hours
    /// (<c>BackgroundJobs:IdempotencyKeyLifetime</c>). Enqueuing again with a key that is already stored for the same
    /// owner queues nothing: the existing job is returned (<see cref="JobEnqueueOutcome.Existing"/>), or refused when it
    /// was queued with another payload (<see cref="JobEnqueueOutcome.KeyReused"/>). The key is stored with the job in
    /// one statement, so two enqueues at the same moment get the same job.
    /// </param>
    /// <param name="owner">
    /// The user the job belongs to (a token's <c>sub</c>), or null. Only the owner (and an operator) may read the job;
    /// see <see cref="JobSnapshot.Owner"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the enqueue.</param>
    Task<JobEnqueueResult> EnqueueAsync<TPayload>(
        TPayload payload,
        string? idempotencyKey = null,
        string? owner = null,
        CancellationToken cancellationToken = default)
        where TPayload : notnull;
}

/// <summary>Reads the state of stored jobs.</summary>
public interface IJobStatusReader
{
    /// <summary>Returns the job, or <c>null</c> when no job has this id (or it was purged after its retention period).</summary>
    Task<JobSnapshot?> GetAsync(JobId id, CancellationToken cancellationToken = default);
}
