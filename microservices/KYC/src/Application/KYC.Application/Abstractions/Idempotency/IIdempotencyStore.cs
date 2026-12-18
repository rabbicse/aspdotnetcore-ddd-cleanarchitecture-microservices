namespace KYC.Application.Abstractions.Idempotency;

/// <summary>
/// The response to a request that carried an <c>Idempotency-Key</c>, kept so a retry gets the same answer and changes
/// nothing. Saved by the same unit of work as the change the request made: in the metadata of the change's events
/// (atomic with the change) and in the <c>idempotency_keys</c> index.
/// </summary>
/// <param name="Key">
/// SHA-256 (hex) of the scoped key <c>{operation}:{owner}:{Idempotency-Key}</c> (<see cref="IdempotencyKeys.Scope"/>):
/// a fixed length whatever the owner id and the client's key, and no client text in the table.
/// </param>
/// <param name="Operation">The operation the key belongs to (for example <c>customers.create</c>), for diagnostics.</param>
/// <param name="RequestHash">A hash of the request (SHA-256, hex) so a reused key with a different request is refused.</param>
/// <param name="StatusCode">The HTTP status code of the first response.</param>
/// <param name="ResponseBody">The JSON body of the first response (ids only, never personal data); empty for none.</param>
/// <param name="CreatedOn">When it was stored (UTC). The cleanup deletes it once the key's lifetime (24 h) has passed.</param>
public sealed record IdempotencyRecord(
    string Key, string Operation, string RequestHash, int StatusCode, string ResponseBody, DateTime CreatedOn);

/// <summary>Port for the stored idempotency records (the <c>idempotency_keys</c> index of the write database).</summary>
public interface IIdempotencyStore
{
    /// <summary>The stored response for <paramref name="key"/> (the hashed, scoped key), or null.</summary>
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="FindAsync(string, CancellationToken)"/>, and when the index has no record, also looks for one stored
    /// with the changes of the aggregate <paramref name="aggregateId"/> (the change was stored, but the process stopped
    /// before the index was written). A record found that way is written to the index too. Records past their lifetime
    /// are not returned.
    /// </summary>
    Task<IdempotencyRecord?> FindAsync(string key, Guid aggregateId, CancellationToken cancellationToken) =>
        FindAsync(key, cancellationToken);

    /// <summary>
    /// Staged; saved by the next <c>IUnitOfWork.SaveChangesAsync</c>, with the change. When another request stored the
    /// same key first (it changed the same aggregate at the same moment), that save throws
    /// <see cref="IdempotencyKeyInUseException"/> and nothing is saved.
    /// </summary>
    void Add(IdempotencyRecord record);
}

/// <summary>
/// Another request with the same <c>Idempotency-Key</c> was stored first (it ran at the same moment): nothing of this
/// request was saved. Use cases answer 409; retrying the request then returns the stored response.
/// </summary>
public sealed class IdempotencyKeyInUseException : Exception
{
    public IdempotencyKeyInUseException()
        : base("Another request with the same idempotency key was stored first.")
    {
    }

    public IdempotencyKeyInUseException(string message) : base(message)
    {
    }

    public IdempotencyKeyInUseException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
