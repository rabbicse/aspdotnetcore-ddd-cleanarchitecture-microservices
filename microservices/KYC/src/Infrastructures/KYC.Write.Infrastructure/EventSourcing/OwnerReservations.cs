using System.Text.Json;
using KYC.Domain.Aggregates.CustomerAggregate;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// One live customer per owner (ADR 0006), kept in the stream <c>customerowner-{ownerId}</c>: its last event says which
/// customer holds the owner (<see cref="ReservedEventType"/>) or that nobody does (<see cref="ReleasedEventType"/>).
/// Every change is an append with the expected revision, so two registrations of one user cannot both take it.
/// </summary>
/// <remarks>
/// A reservation counts while the customer it names exists and is not deleted, or, when that customer's stream does
/// not exist yet, for <see cref="EventSourcingOptions.OwnerReservationGrace"/> (the registration appends the customer
/// right after the reservation; a registration that died in between must not block the user for ever).
/// </remarks>
public sealed partial class OwnerReservations(
    IEventStreamStore store,
    CustomerStreamReader customers,
    TimeProvider clock,
    IOptions<EventSourcingOptions> options,
    ILogger<OwnerReservations> logger)
{
    public const string ReservedEventType = "CustomerOwnerReserved";
    public const string ReleasedEventType = "CustomerOwnerReleased";

    private const int MaxAttempts = 5;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Whether a live (or just registering) customer holds <paramref name="ownerId"/>.</summary>
    public async Task<bool> IsHeldAsync(string ownerId, CancellationToken cancellationToken)
    {
        var last = await store.ReadLastEventAsync(CustomerStreams.Owner(ownerId), cancellationToken).ConfigureAwait(false);
        return last is not null && await HolderOf(last, cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>The customer holding <paramref name="ownerId"/>, or null.</summary>
    public async Task<Guid?> HolderAsync(string ownerId, CancellationToken cancellationToken)
    {
        var last = await store.ReadLastEventAsync(CustomerStreams.Owner(ownerId), cancellationToken).ConfigureAwait(false);
        return last is null ? null : await HolderOf(last, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes <paramref name="customerId"/> the holder of <paramref name="ownerId"/>. Holding it already is fine (a repeat
    /// of the same registration).
    /// </summary>
    /// <exception cref="OwnerAlreadyHasCustomerException">Another live customer holds the owner.</exception>
    public async Task ReserveAsync(string ownerId, Guid customerId, CancellationToken cancellationToken)
    {
        var stream = CustomerStreams.Owner(ownerId);
        for (var attempt = 1; ; attempt++)
        {
            var last = await store.ReadLastEventAsync(stream, cancellationToken).ConfigureAwait(false);
            if (last is not null)
            {
                var holder = await HolderOf(last, cancellationToken).ConfigureAwait(false);
                if (holder == customerId)
                {
                    return;
                }

                if (holder is not null)
                {
                    LogTaken(logger, customerId);
                    throw new OwnerAlreadyHasCustomerException();
                }
            }

            try
            {
                await store.AppendAsync(
                    stream, last?.Revision ?? ExpectedRevision.NoStream, [Event(ReservedEventType, customerId)], cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (WrongExpectedRevisionException exception) when (attempt < MaxAttempts)
            {
                // Someone else changed the reservation in between: look again.
                LogRetry(logger, customerId, attempt, exception.ActualRevision);
                await store.WaitUntilReadableAsync(exception, clock, cancellationToken).ConfigureAwait(false);
            }
            catch (WrongExpectedRevisionException exception)
            {
                throw new OwnerAlreadyHasCustomerException(exception);
            }
        }
    }

    /// <summary>
    /// Gives <paramref name="ownerId"/> up when <paramref name="customerId"/> holds it (the customer was deleted). Best
    /// effort: a deleted customer no longer counts as the holder anyway.
    /// </summary>
    public async Task ReleaseAsync(string ownerId, Guid customerId, CancellationToken cancellationToken)
    {
        var stream = CustomerStreams.Owner(ownerId);
        var last = await store.ReadLastEventAsync(stream, cancellationToken).ConfigureAwait(false);
        if (last is null || last.EventType != ReservedEventType || Read(last) != customerId)
        {
            return;
        }

        try
        {
            await store.AppendAsync(stream, last.Revision, [Event(ReleasedEventType, customerId)], cancellationToken)
                .ConfigureAwait(false);
        }
        catch (WrongExpectedRevisionException)
        {
            // Changed in between: whoever changed it decided.
        }
    }

    private async Task<Guid?> HolderOf(StoredEvent last, CancellationToken cancellationToken)
    {
        if (last.EventType != ReservedEventType)
        {
            return null;
        }

        var holder = Read(last);
        var customer = await customers.LoadAsync(holder, cancellationToken).ConfigureAwait(false);
        if (customer is null)
        {
            // Reserved, but the customer is not stored (yet): a registration in flight, or one that died.
            return clock.GetUtcNow().UtcDateTime - last.CreatedUtc < options.Value.OwnerReservationGrace ? holder : null;
        }

        return customer.IsDeleted ? null : holder;
    }

    private static EventToAppend Event(string type, Guid customerId) => new(
        Guid.NewGuid(), type, JsonSerializer.SerializeToUtf8Bytes(new Reservation(customerId), Json), EventMetadata.Capture([]).ToUtf8());

    private static Guid Read(StoredEvent stored) =>
        JsonSerializer.Deserialize<Reservation>(stored.Data.Span, Json)?.CustomerId ?? Guid.Empty;

    private sealed record Reservation(Guid CustomerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Customer {CustomerId}: its owner already has a live customer")]
    private static partial void LogTaken(ILogger logger, Guid customerId);

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Customer {CustomerId}: the owner's reservation changed concurrently (attempt {Attempt}, now at {Revision}); reading it again")]
    private static partial void LogRetry(ILogger logger, Guid customerId, int attempt, long? revision);
}
