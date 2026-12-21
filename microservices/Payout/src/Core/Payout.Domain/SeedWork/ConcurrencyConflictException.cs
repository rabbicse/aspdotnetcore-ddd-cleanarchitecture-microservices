namespace Payout.Domain.SeedWork;

/// <summary>
/// The aggregate was changed by someone else after it was loaded (its <c>Version</c>, or the processor's lease token,
/// is not the one this change read), so nothing was saved. Thrown by the unit of work. Not a broken rule: loading the
/// aggregate again and repeating the change may succeed (an API answers 409; a consumer retries; the processor drops
/// its round).
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public const string DefaultMessage =
        "The payout was changed by someone else at the same moment; nothing was saved. Load it again and retry.";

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
