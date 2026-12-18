using KYC.Application.Abstractions.Idempotency;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// <see cref="IIdempotencyStore"/> for the event-sourced write side. Records a use case stages are taken by the unit of
/// work (<see cref="TakeStaged"/>), stored in the metadata of the change's first event and then in the index. Lookups
/// read the index; given the aggregate, a miss also reads its stream's metadata (the process stopped between the append
/// and the index write) and repairs the index.
/// </summary>
public sealed class EventSourcedIdempotencyStore(
    IIdempotencyIndex index,
    IEventStreamStore store,
    TimeProvider clock,
    IOptions<IdempotencyOptions> options) : IIdempotencyStore
{
    private readonly List<IdempotencyRecord> _staged = [];

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        index.FindAsync(key, cancellationToken);

    public async Task<IdempotencyRecord?> FindAsync(string key, Guid aggregateId, CancellationToken cancellationToken)
    {
        var indexed = await index.FindAsync(key, cancellationToken).ConfigureAwait(false);
        if (indexed is not null)
        {
            return indexed;
        }

        var recovered = await FindInStreamAsync(CustomerStreams.Customer(aggregateId), key, cancellationToken)
            .ConfigureAwait(false);
        if (recovered is not null)
        {
            await index.AddAsync([recovered], cancellationToken).ConfigureAwait(false);
        }

        return recovered;
    }

    public void Add(IdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _staged.Add(record);
    }

    /// <summary>The staged records, which the caller now stores; the store forgets them.</summary>
    public IReadOnlyList<IdempotencyRecord> TakeStaged()
    {
        var taken = _staged.ToList();
        _staged.Clear();
        return taken;
    }

    /// <summary>
    /// The record of <paramref name="key"/> stored with the events of <paramref name="stream"/>, or null (also when it
    /// is past the key lifetime: an expired key no longer answers).
    /// </summary>
    public async Task<IdempotencyRecord?> FindInStreamAsync(string stream, string key, CancellationToken cancellationToken)
    {
        var events = await store.ReadStreamAsync(stream, cancellationToken).ConfigureAwait(false);
        var notBefore = clock.GetUtcNow().UtcDateTime - options.Value.KeyLifetime;
        return events
            .SelectMany(stored => EventMetadata.From(stored.Metadata).Idempotency)
            .LastOrDefault(record => record.Key == key && record.CreatedOn >= notBefore);
    }
}
