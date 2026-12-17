using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Repositories;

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
    public Task<Customer?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Customers.IgnoreQueryFilters().SingleOrDefaultAsync(customer => customer.Id == id, cancellationToken);

    /// <inheritdoc />
    /// <remarks>The soft-delete filter leaves deleted customers out, so a user whose customer was deleted can register again.</remarks>
    public Task<bool> ExistsForOwnerAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return dbContext.Customers.AnyAsync(customer => customer.OwnerId == ownerId, cancellationToken);
    }

    /// <inheritdoc />
    public void Remove(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        dbContext.Customers.Remove(customer);
    }
}
