using System.Runtime.CompilerServices;
using KurrentDB.Client;
using KYC.Write.Infrastructure.EventSourcing;

namespace KYC.EventStore.EventStoreDB.Infrastructure;

/// <summary>
/// <see cref="IEventStreamStore"/> on EventStoreDB / KurrentDB through the maintained KurrentDB.Client (ADR 0006).
/// Appends use the expected revision; the subscription is a catch-up subscription to <c>$all</c> with a server-side
/// stream-prefix filter, so it needs no system projections.
/// </summary>
public sealed class KurrentEventStreamStore(KurrentDBClient client) : IEventStreamStore
{
    public async Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken)
    {
        var read = client.ReadStreamAsync(Direction.Forwards, stream, StreamPosition.Start, cancellationToken: cancellationToken);
        if (await read.ReadState.ConfigureAwait(false) == ReadState.StreamNotFound)
        {
            return [];
        }

        var events = new List<StoredEvent>();
        await foreach (var resolved in read)
        {
            events.Add(ToStored(resolved));
        }

        return events;
    }

    public async Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken)
    {
        var read = client.ReadStreamAsync(
            Direction.Backwards, stream, StreamPosition.End, maxCount: 1, cancellationToken: cancellationToken);
        if (await read.ReadState.ConfigureAwait(false) == ReadState.StreamNotFound)
        {
            return null;
        }

        await foreach (var resolved in read)
        {
            return ToStored(resolved);
        }

        return null;
    }

    public async Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        var expected = expectedRevision == ExpectedRevision.NoStream
            ? StreamState.NoStream
            : StreamState.StreamRevision((ulong)expectedRevision);
        var data = events.Select(e => new EventData(Uuid.FromGuid(e.EventId), e.EventType, e.Data, e.Metadata));

        try
        {
            var result = await client.AppendToStreamAsync(stream, expected, data, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return (long)result.NextExpectedStreamState.ToInt64();
        }
        catch (WrongExpectedVersionException exception)
        {
            long? actual = exception.ActualStreamState == StreamState.NoStream ? null : exception.ActualStreamState.ToInt64();
            throw new WrongExpectedRevisionException(stream, expectedRevision, actual, exception);
        }
    }

    public async Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken)
    {
        var read = client.ReadAllAsync(Direction.Backwards, Position.End, maxCount: 1, cancellationToken: cancellationToken);
        await foreach (var resolved in read)
        {
            if (resolved.OriginalPosition is { } position)
            {
                return new GlobalPosition(position.CommitPosition, position.PreparePosition);
            }
        }

        return null;
    }

    public async IAsyncEnumerable<StoredEvent> SubscribeAsync(
        GlobalPosition? after, string streamPrefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var start = after is { } p ? FromAll.After(new Position(p.CommitPosition, p.PreparePosition)) : FromAll.Start;
        await using var subscription = client.SubscribeToAll(
            start,
            filterOptions: new SubscriptionFilterOptions(StreamFilter.Prefix(streamPrefix)),
            cancellationToken: cancellationToken);

        await foreach (var message in subscription.Messages.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (message is StreamMessage.Event(var resolved))
            {
                yield return ToStored(resolved);
            }
        }
    }

    private static StoredEvent ToStored(ResolvedEvent resolved)
    {
        var record = resolved.Event;
        var position = resolved.OriginalPosition ?? record.Position;
        return new StoredEvent(
            record.EventStreamId,
            record.EventId.ToGuid(),
            record.EventType,
            record.Data,
            record.Metadata,
            record.EventNumber.ToInt64(),
            new GlobalPosition(position.CommitPosition, position.PreparePosition),
            DateTime.SpecifyKind(record.Created, DateTimeKind.Utc));
    }
}
