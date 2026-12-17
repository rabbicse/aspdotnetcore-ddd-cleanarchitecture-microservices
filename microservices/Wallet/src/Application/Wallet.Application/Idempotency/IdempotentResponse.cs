using System.Security.Cryptography;
using System.Text.Json;
using Wallet.Application.Abstractions;

namespace Wallet.Application.Idempotency;

/// <summary>What happened to a request that carried an <c>Idempotency-Key</c>.</summary>
public enum IdempotentOutcome
{
    /// <summary>First time: the change was made and its response stored with the key.</summary>
    Created,

    /// <summary>The same key and the same request again: the stored response, nothing changed.</summary>
    Replayed,

    /// <summary>The key was used before for a different request: refused (HTTP 422), nothing changed.</summary>
    KeyReused,

    /// <summary>The same key and request are still being processed by an earlier request: refused (HTTP 409), retry later.</summary>
    InProgress,
}

/// <summary>The answer to an idempotent command. <see cref="Body"/> is null for <see cref="IdempotentOutcome.KeyReused"/> and <see cref="IdempotentOutcome.InProgress"/>.</summary>
public sealed record IdempotentResponse<T>(IdempotentOutcome Outcome, T? Body)
    where T : class;

/// <summary>Factories for <see cref="IdempotentResponse{T}"/>.</summary>
public static class IdempotentResponse
{
    public static IdempotentResponse<T> Created<T>(T body) where T : class => new(IdempotentOutcome.Created, body);

    public static IdempotentResponse<T> Replayed<T>(T body) where T : class => new(IdempotentOutcome.Replayed, body);

    public static IdempotentResponse<T> KeyReused<T>() where T : class => new(IdempotentOutcome.KeyReused, null);

    public static IdempotentResponse<T> InProgress<T>() where T : class => new(IdempotentOutcome.InProgress, null);
}

/// <summary>
/// What the <c>idempotency_keys</c> table knows about a key, for one request: an earlier answer (<see cref="Answer"/>),
/// or nothing, and then the use case does the work and stores its response with <see cref="Remember{T}"/>.
/// </summary>
/// <typeparam name="T">The response body.</typeparam>
public sealed class IdempotencyCheck<T>
    where T : class
{
    internal IdempotencyCheck(string key, string requestHash, IdempotencyRecord? existing, IdempotentResponse<T>? answer)
    {
        Key = key;
        RequestHash = requestHash;
        Existing = existing;
        Answer = answer;
    }

    /// <summary>The scoped key.</summary>
    public string Key { get; }

    public string RequestHash { get; }

    /// <summary>The row to reuse, if there is one: expired, or in flight with a lapsed lease (<see cref="CanResume"/>).</summary>
    public IdempotencyRecord? Existing { get; }

    /// <summary>The earlier answer (replayed, refused, or still in progress); null when the request should run.</summary>
    public IdempotentResponse<T>? Answer { get; }

    /// <summary>The same request was left in flight and its lease ran out: resume it with <see cref="IdempotencyRecord.ResourceId"/>.</summary>
    public bool CanResume => Answer is null && Existing is { IsCompleted: false, ResourceId: not null } && !Expired;

    private bool Expired { get; init; }

    internal static IdempotencyCheck<T> Of(string key, string hash, IdempotencyRecord? existing, IdempotentResponse<T>? answer, bool expired) =>
        new(key, hash, existing, answer) { Expired = expired };

    /// <summary>
    /// Stages the response with the key (a new row, or the expired one reused); saved by the same unit of work as the
    /// change. A request that stored nothing before (transfers, withdrawals) uses this.
    /// </summary>
    public void Remember(IIdempotencyStore store, Guid resourceId, int statusCode, T body, DateTime now, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(store);
        var json = JsonSerializer.Serialize(body, IdempotencyKeys.Json);
        if (Existing is null)
        {
            store.Add(IdempotencyRecord.Completed(Key, RequestHash, resourceId, statusCode, json, now, lifetime));
            return;
        }

        Existing.Restart(RequestHash, resourceId, now, lifetime);
        Existing.Complete(statusCode, json);
    }

    /// <summary>
    /// Stages an in-flight record for work done outside the database (a card charge), holding the key for
    /// <paramref name="lease"/>; the caller commits it before doing the work. Returns the record to complete later.
    /// </summary>
    public IdempotencyRecord Begin(IIdempotencyStore store, Guid resourceId, DateTime now, TimeSpan lifetime, TimeSpan lease)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (Existing is null)
        {
            var record = IdempotencyRecord.InFlight(Key, RequestHash, resourceId, now, lifetime, lease);
            store.Add(record);
            return record;
        }

        Existing.Restart(RequestHash, resourceId, now, lifetime, lease);
        return Existing;
    }
}

/// <summary>
/// The idempotency-key rules shared by top-ups, transfers and withdrawals (docs/wallet/README.md, case 3). The key is
/// scoped by the operation and the wallet it spends from, so two customers who pick the same key never meet. The
/// response is stored by the same unit of work as the change; a retry with the same key and request gets it back
/// until the key expires (<see cref="IdempotencyOptions.KeyLifetime"/>).
/// </summary>
public static class IdempotencyKeys
{
    /// <summary>The longest <c>Idempotency-Key</c> header accepted (as in KYC).</summary>
    public const int MaxLength = 200;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The stored key: <c>{operation}:{walletId}:{key}</c>.</summary>
    public static string Scope(string operation, Guid walletId, string key) => $"{operation}:{walletId}:{key}";

    /// <summary>SHA-256 (hex) of the request's canonical JSON, to tell a retry from a different request.</summary>
    public static string Hash<TRequest>(TRequest canonicalRequest) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonicalRequest, Json)));

    /// <summary>
    /// Looks the key up. A completed record answers (replayed, or refused because the request differs); an in-flight
    /// one answers "in progress" while its lease runs, and can be resumed after it; an expired one answers nothing and
    /// is reused. Call it after the ownership check, so a replay never shows another user's answer.
    /// </summary>
    public static async Task<IdempotencyCheck<T>> CheckAsync<T>(
        IIdempotencyStore store, string scopedKey, string requestHash, DateTime now, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(store);
        var stored = await store.FindAsync(scopedKey, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return IdempotencyCheck<T>.Of(scopedKey, requestHash, null, null, expired: false);
        }

        if (stored.IsExpired(now))
        {
            return IdempotencyCheck<T>.Of(scopedKey, requestHash, stored, null, expired: true);
        }

        if (!string.Equals(stored.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return IdempotencyCheck<T>.Of(scopedKey, requestHash, stored, IdempotentResponse.KeyReused<T>(), expired: false);
        }

        if (!stored.IsCompleted)
        {
            var answer = stored.IsLocked(now) || stored.ResourceId is null ? IdempotentResponse.InProgress<T>() : null;
            return IdempotencyCheck<T>.Of(scopedKey, requestHash, stored, answer, expired: false);
        }

        var body = JsonSerializer.Deserialize<T>(stored.ResponseBody!, Json)
            ?? throw new InvalidOperationException($"The stored response for an idempotency key is not a {typeof(T).Name}.");
        return IdempotencyCheck<T>.Of(scopedKey, requestHash, stored, IdempotentResponse.Replayed(body), expired: false);
    }
}
