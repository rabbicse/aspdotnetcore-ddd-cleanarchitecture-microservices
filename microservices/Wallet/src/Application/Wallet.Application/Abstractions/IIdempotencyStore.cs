namespace Wallet.Application.Abstractions;

/// <summary>
/// A request that carried an <c>Idempotency-Key</c> (a row of <c>idempotency_keys</c>): the key, a hash of the request,
/// the id of what it created and the response, so a retry gets the same answer and changes nothing.
/// </summary>
/// <remarks>
/// <para>Top-ups, transfers and withdrawals store the record, with its response, in the same transaction as their
/// change (the top-up's card charge is a Kafka request in the outbox of that transaction, not a call), so a record is
/// always complete.</para>
/// <para>Every record expires at <see cref="ExpiresOn"/> (<see cref="Idempotency.IdempotencyOptions.KeyLifetime"/> after
/// it was stored). An expired record no longer answers: the key is free again, and the cleanup job deletes the row.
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

    /// <summary>The HTTP status code of the response.</summary>
    public int? StatusCode { get; private set; }

    /// <summary>The JSON body of the response.</summary>
    public string? ResponseBody { get; private set; }

    /// <summary>When the request first stored the key (UTC).</summary>
    public DateTime CreatedOn { get; private set; }

    /// <summary>When the key stops answering and may be deleted (UTC).</summary>
    public DateTime ExpiresOn { get; private set; }

    /// <summary>Optimistic-concurrency token; +1 on every change.</summary>
    public int Version { get; private set; }

    public bool IsCompleted => StatusCode is not null;

    public bool IsExpired(DateTime now) => ExpiresOn <= now;

    /// <summary>A finished request: its response, kept for <paramref name="lifetime"/>.</summary>
    public static IdempotencyRecord Completed(
        string key, string requestHash, Guid? resourceId, int statusCode, string responseBody, DateTime now, TimeSpan lifetime)
    {
        var record = new IdempotencyRecord(key);
        record.Reset(requestHash, resourceId, now, lifetime);
        record.StatusCode = statusCode;
        record.ResponseBody = responseBody;
        return record;
    }

    /// <summary>Reuses an expired record for a new request, with its response.</summary>
    public void Restart(string requestHash, Guid? resourceId, int statusCode, string responseBody, DateTime now, TimeSpan lifetime)
    {
        Reset(requestHash, resourceId, now, lifetime);
        StatusCode = statusCode;
        ResponseBody = responseBody;
        Version++;
    }

    private void Reset(string requestHash, Guid? resourceId, DateTime now, TimeSpan lifetime)
    {
        RequestHash = requestHash;
        ResourceId = resourceId;
        CreatedOn = now;
        ExpiresOn = now + lifetime;
    }
}

/// <summary>Port for the <c>idempotency_keys</c> table.</summary>
public interface IIdempotencyStore
{
    /// <summary>The record of <paramref name="key"/>, expired or not; tracked, so its changes are saved by the next unit of work.</summary>
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>Staged; saved by the next <c>IUnitOfWork.SaveChangesAsync</c>. A duplicate key fails that save with <see cref="ConcurrencyConflictException"/>.</summary>
    void Add(IdempotencyRecord record);

    /// <summary>Deletes up to <paramref name="batchSize"/> records that expired at or before <paramref name="now"/>; returns how many.</summary>
    Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken);
}
