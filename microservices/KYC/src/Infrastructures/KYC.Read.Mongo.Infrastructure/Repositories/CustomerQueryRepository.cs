using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.Core.SharedKernel;

namespace KYC.Read.Mongo.Infrastructure.Repositories;

/// <summary>Reads customers from the MongoDB read model.</summary>
/// <remarks>
/// <see cref="IReadDbContext"/> takes no cancellation token yet, so the tokens below are honoured only before the
/// read starts.
/// </remarks>
public class CustomerQueryRepository(IReadDbContext readDbContext) : ICustomerQueryRepository
{
    /// <inheritdoc />
    public async Task<IEnumerable<CustomerQueryModel>> GetAllAsync()
    {
        var (_, customers) = await readDbContext.GetAllCollectionAsync<CustomerQueryModel>();
        return customers;
    }

    /// <inheritdoc />
    public async Task<PagedResult<CustomerQueryModel>> GetAllCollectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (total, customers) = await readDbContext.GetAllCollectionAsync<CustomerQueryModel>();
        return new PagedResult<CustomerQueryModel>(total, customers);
    }

    /// <inheritdoc />
    public async Task<PagedResult<CustomerQueryModel>> GetCollectionAsync(
        int pageNumber = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (total, customers) = await readDbContext.GetCollectionAsync<CustomerQueryModel>(pageNumber, pageSize);
        return new PagedResult<CustomerQueryModel>(total, customers);
    }

    /// <inheritdoc />
    public Task<CustomerQueryModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return readDbContext.GetByIdAsync<CustomerQueryModel, Guid>(id);
    }
}
