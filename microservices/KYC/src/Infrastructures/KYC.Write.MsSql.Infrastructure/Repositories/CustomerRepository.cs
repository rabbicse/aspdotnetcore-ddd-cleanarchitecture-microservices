using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Write.MsSql.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.MsSql.Infrastructure.Repositories;

/// <summary>EF Core implementation of <see cref="ICustomerRepository"/>. Nothing is stored until the unit of work is saved.</summary>
public sealed class CustomerRepository(ApplicationDbContext dbContext) : ICustomerRepository
{
    /// <inheritdoc />
    public async Task AddAsync(Customer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        await dbContext.Customers.AddAsync(customer, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>The customer is tracked, so changes made to it are saved with the unit of work.</remarks>
    public Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Customers.SingleOrDefaultAsync(customer => customer.Id == id, cancellationToken);

    /// <inheritdoc />
    public void Remove(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        dbContext.Customers.Remove(customer);
    }
}
