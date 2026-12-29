using KYC.Application.Abstractions.Identity;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Application.SharedKernel.Services;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>Reads one customer (cache-aside over the read model). A customer may read only their own record (403 otherwise).</summary>
/// <remarks>
/// The customer is cached under a key that includes their <em>generation</em>, itself cached under
/// <see cref="CacheKeyFor"/>. The read-model projection removes the generation after a change. A read that loaded the
/// old state before that and fills the cache afterwards writes under the old generation, which is never read again.
/// This holds across replicas and needs only get, set and remove from the cache server. The one rule: take the
/// generation <em>before</em> reading the store.
/// </remarks>
public class GetCustomerByIdQueryHandler(
    ICustomerQueryRepository repository,
    ICacheService cacheService,
    ICurrentCaller caller)
    : IRequestHandler<GetCustomerByIdQuery, Result<CustomerQueryModel>>
{
    /// <summary>Cache key of a customer's generation. Shared with the read-model projection that invalidates it.</summary>
    public static string CacheKeyFor(Guid id) => $"{nameof(GetCustomerByIdQuery)}_{id}_generation";

    /// <summary>Cache key of the customer within one generation.</summary>
    public static string CustomerCacheKeyFor(Guid id, string generation) => $"{nameof(GetCustomerByIdQuery)}_{id}_{generation}";

    public async Task<Result<CustomerQueryModel>> Handle(
        GetCustomerByIdQuery request,
        CancellationToken cancellationToken)
    {
        var generation = await cacheService.GetOrCreateAsync(
            CacheKeyFor(request.Id), () => Task.FromResult(Guid.NewGuid().ToString("N")));

        // Cache-aside: return the cached customer, or load it from the read database and cache it.
        var customer = await cacheService.GetOrCreateAsync(
            CustomerCacheKeyFor(request.Id, generation),
            () => repository.GetByIdAsync(request.Id, cancellationToken));

        if (customer is null)
        {
            return Result<CustomerQueryModel>.NotFound($"No customer found by Id: {request.Id}");
        }

        return caller.CanAccess(customer.OwnerId)
            ? Result<CustomerQueryModel>.Success(customer)
            : Result<CustomerQueryModel>.Forbidden();
    }
}
