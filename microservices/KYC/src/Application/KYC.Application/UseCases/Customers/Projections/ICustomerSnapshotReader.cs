namespace KYC.Application.UseCases.Customers.Projections;

/// <summary>Reads a customer's current state from the write model, soft-deleted customers included.</summary>
public interface ICustomerSnapshotReader
{
    /// <summary>The customer, or <see langword="null"/> if the write model has never seen it.</summary>
    Task<CustomerSnapshot?> GetAsync(Guid customerId, CancellationToken cancellationToken);
}
