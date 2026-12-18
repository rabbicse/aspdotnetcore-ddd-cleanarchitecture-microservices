namespace Partners.Domain.SeedWork;

/// <summary>
/// A business rule was violated: the request was understood, but the domain does not allow it.
/// A request that breaks one fails in its handler; the consumer retries it, then dead-letters it to partners.dlq.
/// </summary>
public class DomainException : Exception
{
    public DomainException() { }

    public DomainException(string message) : base(message) { }

    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}
