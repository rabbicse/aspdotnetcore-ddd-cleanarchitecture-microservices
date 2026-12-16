using KYC.Application.Abstractions.Identity;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Application.SharedKernel.Services;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>Reads one customer (cache-aside over the read model). A customer may read only their own record (403 otherwise).</summary>
public class GetCustomerByIdQueryHandler(
    ICustomerQueryRepository repository,
    ICacheService cacheService,
    ICurrentCaller caller)
    : IRequestHandler<GetCustomerByIdQuery, Result<CustomerQueryModel>>
{
    /// <summary>Cache key for a single customer. Shared with the read-model projection that invalidates it.</summary>
    public static string CacheKeyFor(Guid id) => $"{nameof(GetCustomerByIdQuery)}_{id}";

    public async Task<Result<CustomerQueryModel>> Handle(
        GetCustomerByIdQuery request,
        CancellationToken cancellationToken)
    {
        // Cache-aside: return the cached customer, or load it from the read database and cache it.
        var customer = await cacheService.GetOrCreateAsync(
            CacheKeyFor(request.Id),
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
