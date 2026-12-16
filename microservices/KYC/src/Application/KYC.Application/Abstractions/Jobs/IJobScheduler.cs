namespace KYC.Application.Abstractions.Jobs;

/// <summary>Identifies a background job.</summary>
public readonly record struct JobId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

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
    /// Optional client-chosen key, unique per job kind and owner. Enqueuing again with a key that is already stored
    /// for the same owner returns the existing job and queues nothing.
    /// </param>
    /// <param name="owner">
    /// The user the job belongs to (a token's <c>sub</c>), or null. Only the owner (and an operator) may read the job;
    /// see <see cref="JobSnapshot.Owner"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the enqueue.</param>
    Task<JobId> EnqueueAsync<TPayload>(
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
