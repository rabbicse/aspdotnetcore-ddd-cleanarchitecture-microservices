namespace KYC.Domain.SeedWork;

/// <summary>
/// Saves everything the use case changed as one atomic operation, then publishes the domain events
/// the changed aggregates raised.
/// </summary>
public interface IUnitOfWork
{
    /// <returns>True when the changes were committed.</returns>
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default);
}
