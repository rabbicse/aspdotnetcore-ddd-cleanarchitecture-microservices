namespace KYC.Domain.SeedWork;

/// <summary>
/// A business rule was violated: the request was understood, but the domain does not allow it
/// (for example verifying a customer that has already been rejected).
/// </summary>
/// <remarks>
/// Use cases translate this into an expected failure (<c>409 Conflict</c>); argument exceptions remain for
/// programming errors such as a missing clock.
/// </remarks>
public class DomainException : Exception
{
    public DomainException(string message) : base(message)
    {
    }

    /// <param name="message">What rule was broken, written for callers (no personal data).</param>
    /// <param name="innerException">What detected it, when that was not the domain itself (for example the store).</param>
    public DomainException(string message, Exception? innerException) : base(message, innerException)
    {
    }
}
