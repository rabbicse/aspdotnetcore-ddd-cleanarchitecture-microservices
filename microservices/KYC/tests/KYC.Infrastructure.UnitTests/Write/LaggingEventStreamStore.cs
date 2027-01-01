using KYC.Write.Infrastructure.EventSourcing;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// An event store that refuses an append because of an event it does not show to readers yet, as EventStoreDB does for
/// some milliseconds: after each refused append, the next <paramref name="hiddenReads"/> reads of that stream miss its
/// last event.
/// </summary>
public sealed class LaggingEventStreamStore(IEventStreamStore inner, int hiddenReads) : IEventStreamStore
{
    private readonly Dictionary<string, int> _hidden = new(StringComparer.Ordinal);

    /// <summary>Hides the last event of <paramref name="stream"/> already now, before any refused append.</summary>
    public void HideNow(string stream) => _hidden[stream] = hiddenReads;

    public async Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken)
    {
        var events = await inner.ReadStreamAsync(stream, cancellationToken);
        return IsHidden(stream) ? events.SkipLast(1).ToList() : events;
    }

    public async Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken)
    {
        var events = await inner.ReadStreamAsync(stream, cancellationToken);
        return (IsHidden(stream) ? events.SkipLast(1) : events).LastOrDefault();
    }

    public async Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken)
    {
        try
        {
            return await inner.AppendAsync(stream, expectedRevision, events, cancellationToken);
        }
        catch (WrongExpectedRevisionException)
        {
            _hidden.TryAdd(stream, hiddenReads);
            throw;
        }
    }

    public Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken) =>
        inner.ReadEndPositionAsync(cancellationToken);

    public IAsyncEnumerable<StoredEvent> SubscribeAsync(
        GlobalPosition? after, string streamPrefix, CancellationToken cancellationToken) =>
        inner.SubscribeAsync(after, streamPrefix, cancellationToken);

    private bool IsHidden(string stream)
    {
        if (!_hidden.TryGetValue(stream, out var left))
        {
            return false;
        }

        _hidden[stream] = Math.Max(0, left - 1);
        return left > 0;
    }
}
