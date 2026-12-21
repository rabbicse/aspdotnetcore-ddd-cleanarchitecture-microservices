namespace Notification.Domain.SeedWork;

/// <summary>
/// The aggregate was changed by someone else after it was loaded: its <c>Version</c> no longer matched, so nothing was
/// stored. Not a broken rule: loading it again and repeating the change may succeed (a consumer retries the event).
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public const string DefaultMessage =
        "The notification was changed by another worker at the same moment; nothing was saved. Load it again and retry.";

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
