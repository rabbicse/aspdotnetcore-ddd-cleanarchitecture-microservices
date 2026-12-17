using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.Core.SharedKernel;
using MongoDB.Driver;

namespace KYC.Read.Mongo.Infrastructure.Repositories;

/// <summary>Reads customers from the MongoDB read model.</summary>
/// <remarks>
/// <see cref="IReadDbContext"/> takes no cancellation token yet, so the tokens below are honoured only before the
/// read starts.
/// </remarks>
public class CustomerQueryRepository(IReadDbContext readDbContext) : ICustomerQueryRepository
{
    /// <inheritdoc />
    public async Task<PagedResult<CustomerQueryModel>> GetAllCollectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (total, customers) = await readDbContext.GetAllCollectionAsync<CustomerQueryModel>();
        return new PagedResult<CustomerQueryModel>(total, customers);
    }

    /// <inheritdoc />
    /// <remarks>Ordered by id, so consecutive pages neither repeat nor skip a customer while the data is unchanged.</remarks>
    public async Task<PagedResult<CustomerQueryModel>> GetCollectionAsync(
        int pageNumber = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (total, customers) = await readDbContext.GetCollectionAsync<CustomerQueryModel>(pageNumber, pageSize);
        return new PagedResult<CustomerQueryModel>(total, customers);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Matches <c>ownerId</c> exactly, through a sparse index created on first use (customers without an owner have no
    /// <c>ownerId</c> field). Should a user ever own more than one customer, the one with the lowest id is returned.
    /// </remarks>
    public async Task<CustomerQueryModel?> GetByOwnerAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        cancellationToken.ThrowIfCancellationRequested();

        var customers = Collection();
        await EnsureOwnerIndexAsync(customers, cancellationToken);

        return await customers
            .Find(Builders<CustomerQueryModel>.Filter.Eq(customer => customer.OwnerId, ownerId))
            .Sort(Builders<CustomerQueryModel>.Sort.Ascending("_id"))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<CustomerQueryModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return readDbContext.GetByIdAsync<CustomerQueryModel, Guid>(id);
    }

    private IMongoCollection<CustomerQueryModel> Collection() =>
        readDbContext.GetDatabaseContext() is IMongoDatabase database
            ? database.GetCollection<CustomerQueryModel>(nameof(CustomerQueryModel))
            : throw new InvalidOperationException("The read database is not MongoDB.");

    // Once per process; creating an index that already exists with the same keys and options is a no-op in MongoDB.
    private static int _ownerIndexCreated;

    private static async Task EnsureOwnerIndexAsync(IMongoCollection<CustomerQueryModel> customers, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _ownerIndexCreated) == 1)
        {
            return;
        }

        await customers.Indexes.CreateOneAsync(
            new CreateIndexModel<CustomerQueryModel>(
                Builders<CustomerQueryModel>.IndexKeys.Ascending(customer => customer.OwnerId),
                new CreateIndexOptions { Name = "ownerId_1", Sparse = true }),
            cancellationToken: cancellationToken);
        Volatile.Write(ref _ownerIndexCreated, 1);
    }
}
