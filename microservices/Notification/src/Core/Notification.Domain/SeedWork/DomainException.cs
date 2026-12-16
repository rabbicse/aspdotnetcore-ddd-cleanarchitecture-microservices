namespace Notification.Domain.SeedWork;

/// <summary>
/// A business rule was violated: the request was understood, but the domain does not allow it.
/// Use cases translate it into an expected failure (<c>409 Conflict</c>); the API's exception handler is the safety net.
/// </summary>
public class DomainException : Exception
{
    public DomainException() { }

    public DomainException(string message) : base(message) { }

    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}
