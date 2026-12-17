using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// Persistence port of the <see cref="Customer"/> aggregate. Changes are only stored when the
/// <see cref="IUnitOfWork"/> is saved. A user (owner) has at most one customer that is not deleted: saving a second one
/// throws <see cref="OwnerAlreadyHasCustomerException"/>.
/// </summary>
public interface ICustomerRepository
{
    /// <summary>Starts tracking a new customer.</summary>
    Task AddAsync(Customer customer, CancellationToken cancellationToken = default);

    /// <summary>Loads a customer for modification, or null when none has the id.</summary>
    Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a customer for modification even when it is deleted (soft delete), or null when none has the id. Only
    /// for use cases that must tell "already deleted" from "never existed", such as a repeated delete.
    /// </summary>
    Task<Customer?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Whether <paramref name="ownerId"/> already owns a customer that is not deleted.</summary>
    /// <remarks>
    /// A fast, friendly check only: the store also guarantees it (at most one customer that is not deleted per owner),
    /// so a registration that raced past this check fails its save with <see cref="OwnerAlreadyHasCustomerException"/>.
    /// </remarks>
    Task<bool> ExistsForOwnerAsync(string ownerId, CancellationToken cancellationToken = default);

    /// <summary>Marks a customer for removal.</summary>
    void Remove(Customer customer);
}
