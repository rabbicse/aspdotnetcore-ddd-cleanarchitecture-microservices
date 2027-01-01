using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// Stores the changes of one use case (ADR 0006): appends each changed customer's new events to its stream with the
/// revision it was loaded at, then writes the idempotency index and publishes the domain events in-process (metrics).
/// Integration events are not staged here: <see cref="Publishing.CustomerEventPublisher"/> derives them from the streams.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A new customer with an owner first reserves the owner (<see cref="OwnerReservations"/>); another live customer
/// holding it is <see cref="OwnerAlreadyHasCustomerException"/>, with nothing stored.</item>
/// <item>The idempotency records the use case staged go into the metadata of the first appended event, so they commit
/// with the change; the <c>idempotency_keys</c> index is written afterwards.</item>
/// <item>A stream that moved since the customer was loaded is a conflict. When it already holds one of this request's
/// keys (another request with the same key got there first), the index is repaired and
/// <see cref="IdempotencyKeyInUseException"/> thrown; otherwise <see cref="ConcurrencyConflictException"/>.</item>
/// <item>A deleted customer gives its owner up (<see cref="OwnerReservations.ReleaseAsync"/>, best effort).</item>
/// </list>
/// There is no transaction to join: in KYC.Worker the inbox's transaction commits after the append (ADR 0006,
/// "Screening results without a shared transaction").
/// </remarks>
public sealed partial class EventSourcedUnitOfWork(
    CustomerSession session,
    IEventStreamStore store,
    CustomerEventSerializer serializer,
    OwnerReservations reservations,
    EventSourcedIdempotencyStore idempotency,
    IIdempotencyIndex index,
    IPublisher publisher,
    TimeProvider clock,
    ILogger<EventSourcedUnitOfWork> logger) : IUnitOfWork
{
    /// <inheritdoc />
    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var staged = idempotency.TakeStaged();
        var changed = session.Customers.Where(customer => customer.DomainEvents.Count > 0).ToList();
        var dispatched = new List<IDomainEvent>();

        var first = true;
        foreach (var customer in changed)
        {
            var events = customer.DomainEvents.ToList();
            var isNew = customer.Version == AggregateRoot<Guid>.NewVersion;

            if (isNew && customer.OwnerId is { } owner)
            {
                await reservations.ReserveAsync(owner, customer.Id, cancellationToken).ConfigureAwait(false);
            }

            var records = first ? staged : [];
            var toAppend = events
                .Select((domainEvent, i) => serializer.Serialize(domainEvent, EventMetadata.Capture(i == 0 ? records : [])))
                .ToList();
            var stream = CustomerStreams.Customer(customer.Id);

            try
            {
                var revision = await store.AppendAsync(stream, customer.Version, toAppend, cancellationToken).ConfigureAwait(false);
                LogAppended(logger, events.Count, customer.Id, revision);
            }
            catch (WrongExpectedRevisionException conflict)
            {
                if (records.Count > 0)
                {
                    // Otherwise the other request's key could be missed, and its repeat reported as a plain conflict.
                    await store.WaitUntilReadableAsync(conflict, clock, cancellationToken).ConfigureAwait(false);
                }

                foreach (var record in records)
                {
                    if (await idempotency.FindInStreamAsync(stream, record.Key, cancellationToken).ConfigureAwait(false) is { } stored)
                    {
                        await index.AddAsync([stored], cancellationToken).ConfigureAwait(false);
                        LogKeyInUse(logger, customer.Id);
                        throw new IdempotencyKeyInUseException(
                            "Another request with the same idempotency key was stored first; nothing was saved.", conflict);
                    }
                }

                LogConflict(logger, customer.Id, customer.Version, conflict.ActualRevision);
                throw new ConcurrencyConflictException(ConcurrencyConflictException.DefaultMessage, conflict);
            }

            first = false;
            if (customer.OwnerId is { } deletedOwner && events.OfType<CustomerDeletedDomainEvent>().Any())
            {
                await ReleaseAsync(deletedOwner, customer.Id, cancellationToken).ConfigureAwait(false);
            }

            customer.MarkCommitted();
            dispatched.AddRange(events);
        }

        // Stored with the change already (or nothing changed: an idempotent repeat); the index only finds them.
        if (staged.Count > 0)
        {
            try
            {
                await index.AddAsync(staged, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (changed.Count > 0)
            {
                // The change and its records are stored; a later lookup with the key repairs the index from the stream.
                LogIndexFailed(logger, exception);
            }
        }

        foreach (var domainEvent in dispatched)
        {
            try
            {
                await publisher.Publish(DomainEventNotification.Wrap(domainEvent), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Stored already: an in-process handler (metrics) must not make the change look failed.
                LogDispatchFailed(logger, exception, domainEvent.MessageType);
            }
        }

        return true;
    }

    private async Task ReleaseAsync(string ownerId, Guid customerId, CancellationToken cancellationToken)
    {
        try
        {
            await reservations.ReleaseAsync(ownerId, customerId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The deleted customer no longer counts as the holder anyway.
            LogReleaseFailed(logger, exception, customerId);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Appended {Count} events to customer {CustomerId}, now at revision {Revision}")]
    private static partial void LogAppended(ILogger logger, int count, Guid customerId, long revision);

    [LoggerMessage(Level = LogLevel.Information, Message = "Customer {CustomerId}: another request with the same idempotency key was stored first")]
    private static partial void LogKeyInUse(ILogger logger, Guid customerId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Customer {CustomerId} changed concurrently: expected revision {Expected}, found {Actual}; nothing stored")]
    private static partial void LogConflict(ILogger logger, Guid customerId, long expected, long? actual);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing the idempotency index failed; the records are in the stream")]
    private static partial void LogIndexFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dispatching {EventType} in-process failed after it was stored")]
    private static partial void LogDispatchFailed(ILogger logger, Exception exception, string eventType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Releasing the owner of deleted customer {CustomerId} failed")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, Guid customerId);
}
