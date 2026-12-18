using KYC.Domain.Aggregates.CustomerAggregate;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>Rebuilds customers from their streams.</summary>
public sealed class CustomerStreamReader(IEventStreamStore store, CustomerEventSerializer serializer)
{
    /// <summary>The customer as its stream says (deleted ones included), or null when it has no stream.</summary>
    public async Task<Customer?> LoadAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var (customer, _) = await LoadWithEventsAsync(customerId, cancellationToken).ConfigureAwait(false);
        return customer;
    }

    /// <summary>The customer and its stored events (for their metadata), or (null, empty) when it has no stream.</summary>
    public async Task<(Customer? Customer, IReadOnlyList<StoredEvent> Events)> LoadWithEventsAsync(
        Guid customerId, CancellationToken cancellationToken)
    {
        var events = await store.ReadStreamAsync(CustomerStreams.Customer(customerId), cancellationToken).ConfigureAwait(false);
        if (events.Count == 0)
        {
            return (null, events);
        }

        var history = events.Select(stored => serializer.Deserialize(stored)
            ?? throw new InvalidOperationException(
                $"Stream {stored.Stream} holds an event of unknown type {stored.EventType} at revision {stored.Revision}."));
        return (Customer.Rehydrate(history.ToList()), events);
    }
}
