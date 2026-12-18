using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// An <see cref="IEventStreamStore"/> in memory, with the same rules as EventStoreDB (expected revisions, one global
/// order, catch-up subscriptions). For tests and the in-process API tests; nothing survives the process.
/// </summary>
public sealed class InMemoryEventStreamStore(TimeProvider? clock = null) : IEventStreamStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly List<StoredEvent> _all = [];
    private readonly Dictionary<string, List<StoredEvent>> _streams = new(StringComparer.Ordinal);
    private readonly List<Channel<StoredEvent>> _subscribers = [];

    /// <summary>Called after every successful append with what was appended (under the store's lock: keep it short).</summary>
    public event Action<IReadOnlyList<StoredEvent>>? Appended;

    /// <summary>Every stored event in the global order.</summary>
    public IReadOnlyList<StoredEvent> All
    {
        get
        {
            lock (_gate)
            {
                return _all.ToList();
            }
        }
    }

    /// <summary>The names of the streams that exist.</summary>
    public IReadOnlyList<string> StreamNames
    {
        get
        {
            lock (_gate)
            {
                return _streams.Keys.ToList();
            }
        }
    }

    public Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<StoredEvent>>(
                _streams.TryGetValue(stream, out var events) ? events.ToList() : []);
        }
    }

    public Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_streams.TryGetValue(stream, out var events) ? events[^1] : null);
        }
    }

    public Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentNullException.ThrowIfNull(events);

        List<StoredEvent> appended;
        lock (_gate)
        {
            _streams.TryGetValue(stream, out var existing);
            long? actual = existing is null ? null : existing.Count - 1;
            if ((actual ?? ExpectedRevision.NoStream) != expectedRevision)
            {
                // Like EventStoreDB: appending exactly the events already there (same ids, same place) succeeds again.
                if (existing is not null && IsRepeat(existing, expectedRevision, events))
                {
                    return Task.FromResult(expectedRevision + events.Count);
                }

                throw new WrongExpectedRevisionException(stream, expectedRevision, actual);
            }

            existing ??= _streams[stream] = [];
            var now = _clock.GetUtcNow().UtcDateTime;
            appended = events.Select((e, i) => new StoredEvent(
                stream, e.EventId, e.EventType, e.Data, e.Metadata, existing.Count + i,
                new GlobalPosition((ulong)(_all.Count + i + 1) * 100, (ulong)(_all.Count + i + 1) * 100), now)).ToList();
            existing.AddRange(appended);
            _all.AddRange(appended);

            foreach (var subscriber in _subscribers)
            {
                foreach (var stored in appended)
                {
                    subscriber.Writer.TryWrite(stored);
                }
            }

            Appended?.Invoke(appended);
        }

        return Task.FromResult(appended[^1].Revision);
    }

    public Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_all.Count == 0 ? (GlobalPosition?)null : _all[^1].Position);
        }
    }

    public async IAsyncEnumerable<StoredEvent> SubscribeAsync(
        GlobalPosition? after, string streamPrefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var live = Channel.CreateUnbounded<StoredEvent>();
        List<StoredEvent> caughtUp;
        lock (_gate)
        {
            caughtUp = _all.ToList();
            _subscribers.Add(live);
        }

        try
        {
            var last = after;
            foreach (var stored in caughtUp)
            {
                if ((last is null || stored.Position > last.Value) && stored.Stream.StartsWith(streamPrefix, StringComparison.Ordinal))
                {
                    yield return stored;
                }

                if (last is null || stored.Position > last.Value)
                {
                    last = stored.Position;
                }
            }

            await foreach (var stored in live.Reader.ReadAllAsync(cancellationToken))
            {
                if ((last is null || stored.Position > last.Value) && stored.Stream.StartsWith(streamPrefix, StringComparison.Ordinal))
                {
                    yield return stored;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _subscribers.Remove(live);
            }
        }
    }

    private static bool IsRepeat(List<StoredEvent> existing, long expectedRevision, IReadOnlyList<EventToAppend> events)
    {
        var from = expectedRevision + 1;
        return from + events.Count <= existing.Count
               && events.Select((e, i) => existing[(int)(from + i)].EventId == e.EventId).All(same => same);
    }
}
