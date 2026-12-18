using KYC.Application.UseCases.Customers.Projections;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>Reads a customer's current state for the projections by replaying its stream, deleted customers included.</summary>
public sealed class CustomerSnapshotReader(CustomerStreamReader reader) : ICustomerSnapshotReader
{
    public async Task<CustomerSnapshot?> GetAsync(Guid customerId, CancellationToken cancellationToken) =>
        await reader.LoadAsync(customerId, cancellationToken).ConfigureAwait(false) is { } customer
            ? CustomerSnapshot.From(customer)
            : null;
}
