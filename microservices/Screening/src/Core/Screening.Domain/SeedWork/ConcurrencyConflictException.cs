namespace Screening.Domain.SeedWork;

/// <summary>
/// The unit of work could not commit because another request changed the same aggregate first (its concurrency token,
/// <c>sanctions_entries.version</c> or <c>screening_checks.screened_name</c>, no longer matched). Nothing was saved.
/// Use cases answer <c>409 Conflict</c>; the client may retry. As in KYC, it lives in the domain's SeedWork next to
/// <see cref="DomainException"/>.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException() { }

    public ConcurrencyConflictException(string message) : base(message) { }

    public ConcurrencyConflictException(string message, Exception innerException) : base(message, innerException) { }
}
