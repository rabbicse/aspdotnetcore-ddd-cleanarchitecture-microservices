using KYC.Write.Infrastructure.EventSourcing;

namespace KYC.API.Tests;

/// <summary>
/// The in-memory event store, with a seam for <see cref="KycApiFactory.SimulateConcurrentRequestOnNextAppend"/>: when
/// armed, the next creation of a customer stream is preceded by another request storing the same events (new event ids,
/// same metadata, so the same idempotency record), and the request in hand then finds the stream taken.
/// </summary>
public sealed class RacingEventStreamStore(InMemoryEventStreamStore inner) : IEventStreamStore
{
    private int _armed;

    public void Arm() => Interlocked.Exchange(ref _armed, 1);

    public Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken) =>
        inner.ReadStreamAsync(stream, cancellationToken);

    public Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken) =>
        inner.ReadLastEventAsync(stream, cancellationToken);

    public async Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken)
    {
        if (expectedRevision == ExpectedRevision.NoStream
            && stream.StartsWith(CustomerStreams.CustomerPrefix, StringComparison.Ordinal)
            && Interlocked.Exchange(ref _armed, 0) == 1)
        {
            await inner.AppendAsync(
                stream, expectedRevision, events.Select(e => e with { EventId = Guid.NewGuid() }).ToList(),
                cancellationToken);
        }

        return await inner.AppendAsync(stream, expectedRevision, events, cancellationToken);
    }

    public Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken) =>
        inner.ReadEndPositionAsync(cancellationToken);

    public IAsyncEnumerable<StoredEvent> SubscribeAsync(
        GlobalPosition? after, string streamPrefix, CancellationToken cancellationToken) =>
        inner.SubscribeAsync(after, streamPrefix, cancellationToken);
}
