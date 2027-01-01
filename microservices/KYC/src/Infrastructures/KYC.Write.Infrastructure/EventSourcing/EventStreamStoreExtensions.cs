namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>Reads that follow a refused append.</summary>
public static class EventStreamStoreExtensions
{
    private const int MaxReads = 100;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Waits until the event that made the store refuse an append can be read. EventStoreDB checks the expected revision
    /// against events it has accepted but does not show to readers yet, so a read right after
    /// <see cref="WrongExpectedRevisionException"/> can miss the very event that caused it (measured: up to 31 ms).
    /// </summary>
    /// <returns>
    /// False when the event did not become readable within about a second; true at once when the store did not say
    /// which revision the stream is at.
    /// </returns>
    public static async Task<bool> WaitUntilReadableAsync(
        this IEventStreamStore store, WrongExpectedRevisionException conflict, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(conflict);

        if (conflict.ActualRevision is not { } revision)
        {
            return true;
        }

        for (var read = 1; ; read++)
        {
            var last = await store.ReadLastEventAsync(conflict.Stream, cancellationToken).ConfigureAwait(false);
            if (last?.Revision >= revision)
            {
                return true;
            }

            if (read == MaxReads)
            {
                return false;
            }

            await Task.Delay(Pause, clock, cancellationToken).ConfigureAwait(false);
        }
    }
}
