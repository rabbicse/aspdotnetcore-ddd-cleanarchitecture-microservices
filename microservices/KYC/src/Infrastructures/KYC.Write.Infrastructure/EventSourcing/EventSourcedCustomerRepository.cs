using KYC.Domain.Aggregates.CustomerAggregate;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// <see cref="ICustomerRepository"/> on the customer streams (ADR 0006): a customer is loaded by replaying its stream,
/// and stored by the unit of work, which appends its new events with the revision it was loaded at.
/// </summary>
public sealed class EventSourcedCustomerRepository(
    CustomerStreamReader reader, CustomerSession session, OwnerReservations reservations) : ICustomerRepository
{
    /// <inheritdoc />
    public Task AddAsync(Customer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        session.Track(customer);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await GetByIdIncludingDeletedAsync(id, cancellationToken).ConfigureAwait(false) is { IsDeleted: false } customer
            ? customer
            : null;

    /// <inheritdoc />
    public async Task<Customer?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (session.Find(id) is { } tracked)
        {
            return tracked;
        }

        var customer = await reader.LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (customer is not null)
        {
            session.Track(customer);
        }

        return customer;
    }

    /// <inheritdoc />
    /// <remarks>Reads the owner's reservation: a deleted customer no longer holds it, so the user may register again.</remarks>
    public Task<bool> ExistsForOwnerAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return reservations.IsHeldAsync(ownerId, cancellationToken);
    }
}
