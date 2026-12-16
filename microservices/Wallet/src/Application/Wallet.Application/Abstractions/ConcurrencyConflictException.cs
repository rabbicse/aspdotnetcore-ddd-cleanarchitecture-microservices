namespace Wallet.Application.Abstractions;

/// <summary>
/// The unit of work could not commit because another request changed the same data first: the wallet's
/// <c>version</c> no longer matched (optimistic concurrency), or the same idempotency key was stored at the same time.
/// Nothing was saved. Use cases answer <c>409 Conflict</c>; the client may retry.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException() { }

    public ConcurrencyConflictException(string message) : base(message) { }

    public ConcurrencyConflictException(string message, Exception innerException) : base(message, innerException) { }
}
