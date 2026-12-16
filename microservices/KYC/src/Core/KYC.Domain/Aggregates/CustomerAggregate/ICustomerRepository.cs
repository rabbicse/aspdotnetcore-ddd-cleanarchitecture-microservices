using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// Persistence port of the <see cref="Customer"/> aggregate. Changes are only stored when the
/// <see cref="IUnitOfWork"/> is saved.
/// </summary>
public interface ICustomerRepository
{
    /// <summary>Starts tracking a new customer.</summary>
    Task AddAsync(Customer customer, CancellationToken cancellationToken = default);

    /// <summary>Loads a customer for modification, or null when none has the id.</summary>
    Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Whether <paramref name="ownerId"/> already owns a customer that is not deleted.</summary>
    Task<bool> ExistsForOwnerAsync(string ownerId, CancellationToken cancellationToken = default);

    /// <summary>Marks a customer for removal.</summary>
    void Remove(Customer customer);
}
