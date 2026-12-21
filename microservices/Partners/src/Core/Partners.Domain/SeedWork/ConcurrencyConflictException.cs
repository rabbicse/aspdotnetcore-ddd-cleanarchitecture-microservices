namespace Partners.Domain.SeedWork;

/// <summary>
/// The fake's memory of a key was changed by someone else after it was loaded (its <c>version</c> no longer matched),
/// or another request stored the same key at the same moment: nothing was saved. Not a broken rule: the consumer
/// retries the request, which loads the row again and answers from what is stored.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public const string DefaultMessage =
        "The partner's record was changed by another request at the same moment; nothing was saved. Load it again and retry.";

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
