namespace KYC.Domain.SeedWork;

/// <summary>
/// Stores everything the use case changed, then publishes the domain events the changed aggregates raised in-process.
/// </summary>
public interface IUnitOfWork
{
    /// <returns>True when the changes were stored.</returns>
    /// <exception cref="ConcurrencyConflictException">An aggregate was changed by someone else since it was loaded.</exception>
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default);
}
