namespace Accounting.Application.Abstractions;

/// <summary>
/// The unit of work could not save because a row with the same business key was saved first by someone else (two
/// deliveries of one fact, or two operators reversing one entry, at the same moment). The unique index decided;
/// a retry finds the winner's row and does nothing.
/// </summary>
public sealed class DuplicateEntryException : Exception
{
    public DuplicateEntryException() { }

    public DuplicateEntryException(string message) : base(message) { }

    public DuplicateEntryException(string message, Exception innerException) : base(message, innerException) { }
}
