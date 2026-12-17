namespace Wallet.Application.Abstractions;

/// <summary>
/// The response to a request that carried an <c>Idempotency-Key</c>, kept so a retry gets the same answer and changes
/// nothing. Saved by the same unit of work (same transaction) as the change the request made.
/// </summary>
/// <param name="Key">The <c>Idempotency-Key</c> header, scoped by the caller (for a top-up: <c>top-up:{walletId}:{key}</c>).</param>
/// <param name="RequestHash">A hash of the request (SHA-256, hex) so a reused key with a different request is refused.</param>
/// <param name="StatusCode">The HTTP status code of the first response.</param>
/// <param name="ResponseBody">The JSON body of the first response.</param>
/// <param name="CreatedOn">When it was stored (UTC).</param>
public sealed record IdempotencyRecord(string Key, string RequestHash, int StatusCode, string ResponseBody, DateTime CreatedOn);

/// <summary>Port for the <c>idempotency_keys</c> table.</summary>
public interface IIdempotencyStore
{
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>Staged; saved by the next <c>IUnitOfWork.SaveChangesAsync</c>. A duplicate key fails that save with <see cref="ConcurrencyConflictException"/>.</summary>
    void Add(IdempotencyRecord record);
}
