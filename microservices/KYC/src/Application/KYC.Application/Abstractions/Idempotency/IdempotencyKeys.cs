using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KYC.Application.Abstractions.Idempotency;

/// <summary>What happened to a request that carried an <c>Idempotency-Key</c>.</summary>
public enum IdempotentOutcome
{
    /// <summary>First time (or no key): the change was made and, with a key, its response stored with it.</summary>
    Created,

    /// <summary>The same key and the same request again: the stored response, nothing changed.</summary>
    Replayed,

    /// <summary>The key was used before for a different request: refused (HTTP 422), nothing changed.</summary>
    KeyReused,
}

/// <summary>The answer to an idempotent command. <see cref="Body"/> is unset for <see cref="IdempotentOutcome.KeyReused"/>.</summary>
public sealed record IdempotentResponse<T>(IdempotentOutcome Outcome, T? Body);

/// <summary>Factories for <see cref="IdempotentResponse{T}"/>.</summary>
public static class IdempotentResponse
{
    public static IdempotentResponse<T> Created<T>(T body) => new(IdempotentOutcome.Created, body);

    public static IdempotentResponse<T> Replayed<T>(T body) => new(IdempotentOutcome.Replayed, body);

    public static IdempotentResponse<T> KeyReused<T>() => new(IdempotentOutcome.KeyReused, default);
}

/// <summary>
/// One request's idempotency key, ready to look up and store: the hashed scoped key and the hash of the request.
/// </summary>
/// <param name="Key">The stored key: SHA-256 (hex) of <c>{operation}:{owner}:{Idempotency-Key}</c>.</param>
/// <param name="Operation">The operation, for example <c>customers.create</c>.</param>
/// <param name="RequestHash">SHA-256 (hex) of the scoped key and the request's canonical JSON.</param>
public sealed record IdempotencyContext(string Key, string Operation, string RequestHash);

/// <summary>
/// The idempotency-key rules every <c>POST</c> that creates something follows (docs/api.md, "Idempotency"); the same
/// pattern as the Wallet service, implemented here because services share no code. The key is scoped by the operation
/// and the caller (the owner, a token's <c>sub</c>), so two users who pick the same key never meet. The response is
/// stored by the same unit of work as the change; a retry with the same key and request gets it back.
/// </summary>
public static class IdempotencyKeys
{
    /// <summary>The longest <c>Idempotency-Key</c> header accepted.</summary>
    public const int MaxLength = 200;

    /// <summary>How long a key is kept by default before the cleanup may delete it (24 hours).</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>True when <paramref name="key"/> is an acceptable <c>Idempotency-Key</c>: 1 to 200 characters, not blank.</summary>
    public static bool IsValid(string? key) => !string.IsNullOrWhiteSpace(key) && key.Length <= MaxLength;

    /// <summary>The scoped key before hashing: <c>{operation}:{owner}:{key}</c> (an empty owner with auth off).</summary>
    public static string Scope(string operation, string? owner, string key) => $"{operation}:{owner}:{key}";

    /// <summary>
    /// The context for <paramref name="clientKey"/>, or null when the request carried no key (then nothing is stored).
    /// </summary>
    /// <param name="operation">The operation, for example <c>customers.create</c>.</param>
    /// <param name="owner">Whose key it is: the caller's (or the owner's) user id; null with auth off.</param>
    /// <param name="clientKey">The <c>Idempotency-Key</c> header.</param>
    /// <param name="canonicalRequest">What makes two requests "the same": their meaningful fields, serialized as JSON.</param>
    public static IdempotencyContext? For<TRequest>(string operation, string? owner, string? clientKey, TRequest canonicalRequest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (clientKey is null)
        {
            return null;
        }

        var scoped = Scope(operation, owner, clientKey);

        // The scoped key salts the request hash: the hash of a request with personal data is never the same twice.
        var request = JsonSerializer.SerializeToUtf8Bytes(canonicalRequest, Json);
        var salted = Encoding.UTF8.GetBytes(scoped + "\n").Concat(request).ToArray();

        return new IdempotencyContext(Sha256(Encoding.UTF8.GetBytes(scoped)), operation, Sha256(salted));
    }

    /// <summary>The earlier answer for this key, if there is one: replayed, or refused because the request differs.</summary>
    /// <param name="recoverFrom">
    /// The aggregate the request changes, when known: a record stored with its changes but missing from the index (the
    /// process stopped in between) is found there too. See <see cref="IIdempotencyStore.FindAsync(string, Guid, CancellationToken)"/>.
    /// </param>
    public static async Task<IdempotentResponse<T>?> FindAsync<T>(
        IIdempotencyStore store, IdempotencyContext? context, CancellationToken cancellationToken, Guid? recoverFrom = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (context is null)
        {
            return null;
        }

        var stored = recoverFrom is { } aggregateId
            ? await store.FindAsync(context.Key, aggregateId, cancellationToken).ConfigureAwait(false)
            : await store.FindAsync(context.Key, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return null;
        }

        if (!string.Equals(stored.RequestHash, context.RequestHash, StringComparison.Ordinal))
        {
            return IdempotentResponse.KeyReused<T>();
        }

        var body = stored.ResponseBody.Length == 0
            ? default
            : JsonSerializer.Deserialize<T>(stored.ResponseBody, Json);
        return IdempotentResponse.Replayed(body!);
    }

    /// <summary>
    /// Stages the response with its key (nothing without a key); saved by the same unit of work as the change.
    /// Pass a null <paramref name="body"/> for a response without one (204).
    /// </summary>
    public static void Remember<T>(
        IIdempotencyStore store, IdempotencyContext? context, int statusCode, T? body, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (context is null)
        {
            return;
        }

        var json = body is null ? string.Empty : JsonSerializer.Serialize(body, Json);
        store.Add(new IdempotencyRecord(context.Key, context.Operation, context.RequestHash, statusCode, json, now));
    }

    /// <summary>
    /// An id derived from the key (a version 8 UUID from the SHA-256 of the hashed scoped key and
    /// <paramref name="purpose"/>): every request with the same key and operation gets the same id, so the second one
    /// lands on the stream the first one created.
    /// </summary>
    public static Guid DeriveId(IdempotencyContext context, string purpose)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{purpose}:{context.Key}")).AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8 (custom)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 variant
        return new Guid(bytes, bigEndian: true);
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
