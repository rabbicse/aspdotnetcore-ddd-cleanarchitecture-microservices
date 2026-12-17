namespace Wallet.Application.Abstractions;

/// <summary>
/// A request that carried an <c>Idempotency-Key</c> (a row of <c>idempotency_keys</c>): the key, a hash of the request,
/// the id of what it created and, once it finished, the response, so a retry gets the same answer and changes nothing.
/// </summary>
/// <remarks>
/// <para>A record is <b>completed</b> when it holds a response (<see cref="StatusCode"/> is set). Transfers and
/// withdrawals store a completed record in the same transaction as their change. A top-up calls the card gateway outside
/// the database transaction, so it first commits an <b>in-flight</b> record (no response, a lease in
/// <see cref="LockedUntil"/>), charges the card, then completes the record with the credit in one transaction. A retry
/// while the lease runs is answered "still in progress" (409); after the lease it resumes with the same
/// <see cref="ResourceId"/>, so the gateway, idempotent by that id, charges once.</para>
/// <para>Every record expires at <see cref="ExpiresOn"/> (<see cref="IdempotencyOptions.KeyLifetime"/> after it was
/// stored). An expired record no longer answers: the key is free again, and the cleanup job deletes the row.
/// <see cref="Version"/> is the optimistic-concurrency token: two requests that change one record cannot both commit.</para>
/// </remarks>
public sealed class IdempotencyRecord
{
    /// <summary>For EF Core.</summary>
    private IdempotencyRecord() { }

    private IdempotencyRecord(string key) => Key = key;

    /// <summary>The <c>Idempotency-Key</c> header, scoped by the caller (for a top-up: <c>top-up:{walletId}:{key}</c>).</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>A hash of the request (SHA-256, hex) so a reused key with a different request is refused.</summary>
    public string RequestHash { get; private set; } = string.Empty;

    /// <summary>The id of what the request created: the top-up, transfer or withdrawal id.</summary>
    public Guid? ResourceId { get; private set; }

    /// <summary>The HTTP status code of the response; null while the request is in flight.</summary>
    public int? StatusCode { get; private set; }

    /// <summary>The JSON body of the response; null while the request is in flight.</summary>
    public string? ResponseBody { get; private set; }

    /// <summary>When the request first stored the key (UTC).</summary>
    public DateTime CreatedOn { get; private set; }

    /// <summary>When the key stops answering and may be deleted (UTC).</summary>
    public DateTime ExpiresOn { get; private set; }

    /// <summary>While in flight: until when the request that holds it is presumed alive (UTC). Null once completed.</summary>
    public DateTime? LockedUntil { get; private set; }

    /// <summary>Optimistic-concurrency token; +1 on every change.</summary>
    public int Version { get; private set; }

    public bool IsCompleted => StatusCode is not null;

    public bool IsExpired(DateTime now) => ExpiresOn <= now;

    /// <summary>In flight, and the request that holds it is presumed alive.</summary>
    public bool IsLocked(DateTime now) => !IsCompleted && LockedUntil > now;

    /// <summary>A finished request: its response, kept for <paramref name="lifetime"/>.</summary>
    public static IdempotencyRecord Completed(
        string key, string requestHash, Guid? resourceId, int statusCode, string responseBody, DateTime now, TimeSpan lifetime)
    {
        var record = new IdempotencyRecord(key);
        record.Reset(requestHash, resourceId, now, lifetime, lease: null);
        record.Complete(statusCode, responseBody);
        record.Version = 0;
        return record;
    }

    /// <summary>A request that has started work outside the database (a card charge) and holds the key for <paramref name="lease"/>.</summary>
    public static IdempotencyRecord InFlight(
        string key, string requestHash, Guid resourceId, DateTime now, TimeSpan lifetime, TimeSpan lease)
    {
        var record = new IdempotencyRecord(key);
        record.Reset(requestHash, resourceId, now, lifetime, lease);
        record.Version = 0;
        return record;
    }

    /// <summary>Reuses an expired record for a new request (completed at once, or in flight with a lease).</summary>
    public void Restart(string requestHash, Guid? resourceId, DateTime now, TimeSpan lifetime, TimeSpan? lease = null)
    {
        Reset(requestHash, resourceId, now, lifetime, lease);
        StatusCode = null;
        ResponseBody = null;
        Version++;
    }

    /// <summary>Takes over an in-flight record whose lease ran out (its request died or gave up).</summary>
    public void TakeOver(DateTime now, TimeSpan lease)
    {
        if (IsCompleted)
        {
            throw new InvalidOperationException("A completed idempotency record cannot be taken over.");
        }

        LockedUntil = now + lease;
        Version++;
    }

    /// <summary>Stores the response: later requests with the key get it back.</summary>
    public void Complete(int statusCode, string responseBody)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
        LockedUntil = null;
        Version++;
    }

    private void Reset(string requestHash, Guid? resourceId, DateTime now, TimeSpan lifetime, TimeSpan? lease)
    {
        RequestHash = requestHash;
        ResourceId = resourceId;
        CreatedOn = now;
        ExpiresOn = now + lifetime;
        LockedUntil = now + lease;
    }
}

/// <summary>Port for the <c>idempotency_keys</c> table.</summary>
public interface IIdempotencyStore
{
    /// <summary>The record of <paramref name="key"/>, expired or not; tracked, so its changes are saved by the next unit of work.</summary>
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>Staged; saved by the next <c>IUnitOfWork.SaveChangesAsync</c>. A duplicate key fails that save with <see cref="ConcurrencyConflictException"/>.</summary>
    void Add(IdempotencyRecord record);

    /// <summary>Staged; deleted by the next <c>IUnitOfWork.SaveChangesAsync</c> (a top-up the card gateway declined frees its key).</summary>
    void Remove(IdempotencyRecord record);

    /// <summary>
    /// Ends the lease of an in-flight record at once, outside the unit of work, if it is still at
    /// <paramref name="version"/>: the change after the card charge failed to commit, and the client's retry should
    /// resume it now rather than wait for the lease.
    /// </summary>
    Task ReleaseAsync(string key, int version, DateTime now, CancellationToken cancellationToken);

    /// <summary>Deletes up to <paramref name="batchSize"/> records that expired at or before <paramref name="now"/>; returns how many.</summary>
    Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken);
}
