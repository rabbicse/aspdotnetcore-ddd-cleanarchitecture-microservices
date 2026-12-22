using System.Runtime.CompilerServices;
using KurrentDB.Client;
using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KYC.EventStore.EventStoreDB.Infrastructure;

/// <summary>
/// <see cref="IEventStreamStore"/> on EventStoreDB / KurrentDB through the maintained KurrentDB.Client (ADR 0006).
/// Appends use the expected revision; the subscription is a catch-up subscription to <c>$all</c> with a server-side
/// stream-prefix filter, so it needs no system projections.
/// </summary>
/// <remarks>
/// Against a cluster (the ha overlay), reads and appends that fail because the leader changed are tried again
/// (<see cref="EventStoreRetry"/>); the client finds the new leader meanwhile. The subscription is not: it ends with the
/// error, and its owner (<c>CustomerEventPublisher</c>) subscribes again from its checkpoint.
/// </remarks>
public sealed partial class KurrentEventStreamStore(
    KurrentDBClient client,
    TimeProvider? clock = null,
    ILogger<KurrentEventStreamStore>? logger = null) : IEventStreamStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<KurrentEventStreamStore>.Instance;

    public Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken) =>
        RetryAsync<IReadOnlyList<StoredEvent>>("read", stream, async token =>
        {
            var read = client.ReadStreamAsync(Direction.Forwards, stream, StreamPosition.Start, cancellationToken: token);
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
        }, cancellationToken);

    public Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken) =>
        RetryAsync<StoredEvent?>("read", stream, async token =>
        {
            var read = client.ReadStreamAsync(
                Direction.Backwards, stream, StreamPosition.End, maxCount: 1, cancellationToken: token);
            if (await read.ReadState.ConfigureAwait(false) == ReadState.StreamNotFound)
            {
                return null;
            }

            await foreach (var resolved in read)
            {
                return ToStored(resolved);
            }

            return null;
        }, cancellationToken);

    public async Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        var expected = expectedRevision == ExpectedRevision.NoStream
            ? StreamState.NoStream
            : StreamState.StreamRevision((ulong)expectedRevision);
        // The same ids on every attempt: that is what makes a repeated append idempotent.
        var data = events.Select(e => new EventData(Uuid.FromGuid(e.EventId), e.EventType, e.Data, e.Metadata)).ToList();

        try
        {
            var result = await RetryAsync(
                "append", stream, token => client.AppendToStreamAsync(stream, expected, data, cancellationToken: token),
                cancellationToken).ConfigureAwait(false);
            return (long)result.NextExpectedStreamState.ToInt64();
        }
        catch (WrongExpectedVersionException exception)
        {
            long? actual = exception.ActualStreamState == StreamState.NoStream ? null : exception.ActualStreamState.ToInt64();
            throw new WrongExpectedRevisionException(stream, expectedRevision, actual, exception);
        }
    }

    public Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken) =>
        RetryAsync<GlobalPosition?>("read", "$all", async token =>
        {
            var read = client.ReadAllAsync(Direction.Backwards, Position.End, maxCount: 1, cancellationToken: token);
            await foreach (var resolved in read)
            {
                if (resolved.OriginalPosition is { } position)
                {
                    return new GlobalPosition(position.CommitPosition, position.PreparePosition);
                }
            }

            return null;
        }, cancellationToken);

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

    private Task<T> RetryAsync<T>(
        string operation, string stream, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
        EventStoreRetry.ExecuteAsync(
            call,
            _clock,
            (attempt, exception) => LogRetrying(_logger, exception, operation, stream, attempt),
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Event store {Operation} on {Stream} failed (attempt {Attempt}; leader change?); trying again")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string operation, string stream, int attempt);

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
