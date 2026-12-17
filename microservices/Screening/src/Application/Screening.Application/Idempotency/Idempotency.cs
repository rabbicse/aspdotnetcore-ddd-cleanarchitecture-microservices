using System.Security.Cryptography;
using System.Text.Json;

namespace Screening.Application.Idempotency;

/// <summary>
/// A request that carried an <c>Idempotency-Key</c> (a row of <c>idempotency_keys</c>): the scoped key, a hash of the
/// request and, once it finished, the response, so a retry gets the same answer and changes nothing (docs/idempotency.md).
/// </summary>
/// <remarks>
/// Screening's keyed requests (<c>POST /api/sanctions</c>) change only the database, so the record is stored completed,
/// in the same transaction as the change. A record without a response is a request still running (or one that died
/// before finishing); it answers "in progress" (409) until it expires. Two requests racing on one key: the second
/// insert hits the primary key, its transaction rolls back, and it is answered 409 too.
/// </remarks>
public sealed class IdempotencyRecord
{
    /// <summary>For EF Core.</summary>
    private IdempotencyRecord() { }

    private IdempotencyRecord(string key) => Key = key;

    /// <summary>The scoped key: <c>{operation}:{caller}:{Idempotency-Key}</c>.</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the request's canonical JSON, so a reused key with a different request is refused.</summary>
    public string RequestHash { get; private set; } = string.Empty;

    /// <summary>The id of what the request created.</summary>
    public Guid? ResourceId { get; private set; }

    /// <summary>The HTTP status of the response; null while the request is in flight.</summary>
    public int? StatusCode { get; private set; }

    /// <summary>The JSON body of the response; null while the request is in flight.</summary>
    public string? ResponseBody { get; private set; }

    public DateTime CreatedOnUtc { get; private set; }

    /// <summary>When the key stops answering and may be deleted.</summary>
    public DateTime ExpiresOnUtc { get; private set; }

    public bool IsCompleted => StatusCode is not null;

    public bool IsExpired(DateTime now) => ExpiresOnUtc <= now;

    /// <summary>A finished request and its response, kept for <paramref name="lifetime"/>.</summary>
    public static IdempotencyRecord Completed(
        string key, string requestHash, Guid? resourceId, int statusCode, string responseBody, DateTime now, TimeSpan lifetime)
    {
        var record = new IdempotencyRecord(key);
        record.Restart(requestHash, resourceId, statusCode, responseBody, now, lifetime);
        return record;
    }

    /// <summary>A request that started and has not finished (tests, and a future request that works outside the database).</summary>
    public static IdempotencyRecord InFlight(string key, string requestHash, DateTime now, TimeSpan lifetime) =>
        new(key) { RequestHash = requestHash, CreatedOnUtc = now, ExpiresOnUtc = now + lifetime };

    /// <summary>Reuses an expired record for a new request.</summary>
    public void Restart(string requestHash, Guid? resourceId, int statusCode, string responseBody, DateTime now, TimeSpan lifetime)
    {
        RequestHash = requestHash;
        ResourceId = resourceId;
        StatusCode = statusCode;
        ResponseBody = responseBody;
        CreatedOnUtc = now;
        ExpiresOnUtc = now + lifetime;
    }
}

/// <summary>Port for the <c>idempotency_keys</c> table.</summary>
public interface IIdempotencyStore
{
    /// <summary>The record of <paramref name="key"/>, expired or not; tracked, so a change is saved by the next unit of work.</summary>
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>Staged; saved by the next unit of work. A duplicate key fails that save with <see cref="IdempotencyKeyConflictException"/>.</summary>
    void Add(IdempotencyRecord record);

    /// <summary>Deletes up to <paramref name="batchSize"/> records expired at or before <paramref name="now"/>; returns how many.</summary>
    Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken);
}

/// <summary>
/// The unit of work could not store an idempotency key because another request stored the same key first (the two
/// raced). Nothing was saved; the request is answered "in progress" (409) and may be retried with the same key.
/// </summary>
public sealed class IdempotencyKeyConflictException : Exception
{
    public IdempotencyKeyConflictException() { }

    public IdempotencyKeyConflictException(string message) : base(message) { }

    public IdempotencyKeyConflictException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>How long idempotency keys live (configuration section <c>Idempotency</c>), as in Wallet.</summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>How long a key answers after it was stored (default 24 hours).</summary>
    public TimeSpan KeyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>The periodic deletion of expired keys.</summary>
    public IdempotencyCleanupOptions Cleanup { get; set; } = new();
}

/// <summary>The expired keys' cleanup (<c>Idempotency:Cleanup</c>).</summary>
public sealed class IdempotencyCleanupOptions
{
    /// <summary>Runs the cleanup in this host (on in Screening.API; off in Testing).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The pause between two runs (default 15 minutes).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Rows deleted per statement (default 1,000).</summary>
    public int BatchSize { get; set; } = 1_000;
}

/// <summary>What happened to a request that carried an <c>Idempotency-Key</c>.</summary>
public enum IdempotentOutcome
{
    /// <summary>First time: the change was made and its response stored with the key.</summary>
    Created,

    /// <summary>The same key and request again: the stored response (<c>Idempotency-Replayed: true</c>), nothing changed.</summary>
    Replayed,

    /// <summary>The key was used for a different request: refused (422), nothing changed.</summary>
    KeyReused,

    /// <summary>A request with the same key has not finished: refused (409), retry later.</summary>
    InProgress,
}

/// <summary>The answer to an idempotent command: the status and body to send, and how it came about.</summary>
public sealed record IdempotentResponse<T>(IdempotentOutcome Outcome, int StatusCode, T? Body)
    where T : class;

/// <summary>The idempotency-key rules (docs/idempotency.md, rule 1).</summary>
public static class IdempotencyKeys
{
    /// <summary>The longest <c>Idempotency-Key</c> accepted.</summary>
    public const int MaxLength = 200;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The stored key: <c>{operation}:{caller}:{key}</c>, so two callers who pick the same key never meet.</summary>
    public static string Scope(string operation, string caller, string key) => $"{operation}:{caller}:{key}";

    /// <summary>SHA-256 (hex) of the request's canonical JSON.</summary>
    public static string Hash<TRequest>(TRequest canonicalRequest) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonicalRequest, Json)));

    /// <summary>
    /// The earlier answer for the key, if it has one: replayed (same request, finished), refused (another request) or
    /// in progress. Null when the request should run; then <c>Reusable</c> is the expired record to reuse, if there is one.
    /// </summary>
    public static async Task<(IdempotentResponse<T>? Answer, IdempotencyRecord? Reusable)> CheckAsync<T>(
        IIdempotencyStore store, string scopedKey, string requestHash, DateTime now, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(store);
        var stored = await store.FindAsync(scopedKey, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return (null, null);
        }

        if (stored.IsExpired(now))
        {
            return (null, stored);
        }

        if (!string.Equals(stored.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return (new IdempotentResponse<T>(IdempotentOutcome.KeyReused, 422, null), null);
        }

        if (!stored.IsCompleted)
        {
            return (new IdempotentResponse<T>(IdempotentOutcome.InProgress, 409, null), null);
        }

        var body = JsonSerializer.Deserialize<T>(stored.ResponseBody!, Json)
            ?? throw new InvalidOperationException($"The stored response for an idempotency key is not a {typeof(T).Name}.");
        return (new IdempotentResponse<T>(IdempotentOutcome.Replayed, stored.StatusCode!.Value, body), null);
    }

    /// <summary>Stages the response with the key (a new row, or the expired one reused), saved with the change.</summary>
    public static void Remember<T>(
        IIdempotencyStore store, IdempotencyRecord? reusable, string scopedKey, string requestHash, Guid resourceId,
        int statusCode, T body, DateTime now, TimeSpan lifetime)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(store);
        var json = JsonSerializer.Serialize(body, Json);
        if (reusable is null)
        {
            store.Add(IdempotencyRecord.Completed(scopedKey, requestHash, resourceId, statusCode, json, now, lifetime));
        }
        else
        {
            reusable.Restart(requestHash, resourceId, statusCode, json, now, lifetime);
        }
    }
}
