namespace KYC.Domain.SeedWork;

/// <summary>
/// The aggregate was changed by someone else after it was loaded: its stream is past the revision this change expected,
/// so nothing was stored. Thrown by <see cref="IUnitOfWork.SaveChangesAsync"/>. Not a broken rule: loading the
/// aggregate again and repeating the change may succeed (the API answers 409; a consumer retries).
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public const string DefaultMessage =
        "The customer was changed by another request at the same moment; nothing was saved. Load it again and retry.";

    public ConcurrencyConflictException() : base(DefaultMessage)
    {
    }

    public ConcurrencyConflictException(string message) : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception? innerException) : base(message, innerException)
    {
    }
}
