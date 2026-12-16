using KYC.Application.UseCases.Customers.Projections;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Repositories;

/// <summary>Reads a customer's current state for the projections, deleted customers included.</summary>
public sealed class CustomerSnapshotReader(ApplicationDbContext dbContext) : ICustomerSnapshotReader
{
    public async Task<CustomerSnapshot?> GetAsync(Guid customerId, CancellationToken cancellationToken)
    {
        // The soft-delete filter would hide a deleted customer, and the projections need to see it to forget it.
        var customer = await dbContext.Customers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == customerId, cancellationToken);

        return customer is null ? null : CustomerSnapshot.From(customer);
    }
}
