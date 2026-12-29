using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Application.SharedKernel.Services;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>Returns one page of the customer list, cache-aside.</summary>
/// <remarks>
/// Every page is cached under a key that includes a list <em>generation</em>, itself cached under <see cref="CacheKey"/>.
/// The read-model projection removes <see cref="CacheKey"/> after any change, so the next request starts a new
/// generation and every page cached before the change is never read again (it expires on its own). That includes a page
/// filled after the removal by a read that loaded before it, because the generation is taken before the store is read.
/// </remarks>
public class GetAllCustomerQueryHandler(
    ICustomerQueryRepository repository,
    ICacheService cacheService)
    : IRequestHandler<GetAllCustomerQuery, Result<CustomerPage>>
{
    /// <summary>Cache key of the list generation. Shared with the read-model projection that invalidates it.</summary>
    public const string CacheKey = nameof(GetAllCustomerQuery);

    /// <summary>Cache key of one page within a list generation.</summary>
    public static string PageCacheKeyFor(string generation, int page, int pageSize) =>
        $"{CacheKey}_{generation}_{page}_{pageSize}";

    public async Task<Result<CustomerPage>> Handle(
        GetAllCustomerQuery request,
        CancellationToken cancellationToken)
    {
        var generation = await cacheService.GetOrCreateAsync(
            CacheKey, () => Task.FromResult(Guid.NewGuid().ToString("N")));

        // Cache-aside: return the cached page, or load it from the read database and cache it.
        var page = await cacheService.GetOrCreateAsync(
            PageCacheKeyFor(generation, request.Page, request.PageSize),
            async () =>
            {
                var result = await repository.GetCollectionAsync(request.Page, request.PageSize, cancellationToken);
                return new CustomerPage(result.Total, request.Page, request.PageSize, result.Items);
            });

        return Result<CustomerPage>.Success(page);
    }
}
