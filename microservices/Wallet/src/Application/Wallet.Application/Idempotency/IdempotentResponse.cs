using System.Security.Cryptography;
using System.Text;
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
}

/// <summary>The answer to an idempotent command. <see cref="Body"/> is null only for <see cref="IdempotentOutcome.KeyReused"/>.</summary>
public sealed record IdempotentResponse<T>(IdempotentOutcome Outcome, T? Body)
    where T : class;

/// <summary>Factories for <see cref="IdempotentResponse{T}"/>.</summary>
public static class IdempotentResponse
{
    public static IdempotentResponse<T> Created<T>(T body) where T : class => new(IdempotentOutcome.Created, body);

    public static IdempotentResponse<T> Replayed<T>(T body) where T : class => new(IdempotentOutcome.Replayed, body);

    public static IdempotentResponse<T> KeyReused<T>() where T : class => new(IdempotentOutcome.KeyReused, null);
}

/// <summary>
/// The idempotency-key rules shared by top-ups, transfers and withdrawals (docs/wallet/README.md, case 3). The key is
/// scoped by the operation and the wallet it spends from, so two customers who pick the same key never meet. The
/// response is stored by the same unit of work as the change; a retry with the same key and request gets it back.
/// </summary>
public static class IdempotencyKeys
{
    /// <summary>The longest <c>Idempotency-Key</c> header accepted (as in KYC).</summary>
    public const int MaxLength = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The stored key: <c>{operation}:{walletId}:{key}</c>.</summary>
    public static string Scope(string operation, Guid walletId, string key) => $"{operation}:{walletId}:{key}";

    /// <summary>SHA-256 (hex) of the request's canonical JSON, to tell a retry from a different request.</summary>
    public static string Hash<TRequest>(TRequest canonicalRequest) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonicalRequest, Json)));

    /// <summary>
    /// A stable id derived from the scoped key: a retry after a failed save reuses it, so an idempotent partner (the
    /// card gateway, by top-up id) does the work once.
    /// </summary>
    public static Guid DeterministicId(string scopedKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(scopedKey)).AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80); // version 8: a custom, name-based UUID (RFC 9562)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>The earlier answer for this key, if there is one: replayed, or refused because the request differs.</summary>
    public static async Task<IdempotentResponse<T>?> FindAsync<T>(
        IIdempotencyStore store, string scopedKey, string requestHash, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(store);
        var stored = await store.FindAsync(scopedKey, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return null;
        }

        if (!string.Equals(stored.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return IdempotentResponse.KeyReused<T>();
        }

        var body = JsonSerializer.Deserialize<T>(stored.ResponseBody, Json)
            ?? throw new InvalidOperationException($"The stored response for an idempotency key is not a {typeof(T).Name}.");
        return IdempotentResponse.Replayed(body);
    }

    /// <summary>Stages the response with its key; saved by the same unit of work as the change.</summary>
    public static void Remember<T>(
        IIdempotencyStore store, string scopedKey, string requestHash, int statusCode, T body, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.Add(new IdempotencyRecord(scopedKey, requestHash, statusCode, JsonSerializer.Serialize(body, Json), now));
    }
}
