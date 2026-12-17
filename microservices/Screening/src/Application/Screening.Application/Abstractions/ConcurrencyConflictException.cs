namespace Screening.Application.Abstractions;

/// <summary>
/// The unit of work could not commit because another request changed the same row first (its <c>version</c> no longer
/// matched). Nothing was saved. Use cases answer <c>409 Conflict</c>; the client may retry.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException() { }

    public ConcurrencyConflictException(string message) : base(message) { }

    public ConcurrencyConflictException(string message, Exception innerException) : base(message, innerException) { }
}
