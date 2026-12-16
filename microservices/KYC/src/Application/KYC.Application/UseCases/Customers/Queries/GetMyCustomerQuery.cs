using KYC.Application.Abstractions.Identity;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>The caller's own customer record (<c>GET /api/customers/me</c>).</summary>
public sealed record GetMyCustomerQuery : IRequest<Result<CustomerQueryModel>>;

/// <summary>
/// Finds the customer whose owner is the caller (the token's <c>sub</c>) in the read model. Not cached: the cache is
/// keyed by customer id. Like every read it is eventually consistent, so a customer registered a moment ago may not be
/// found yet. Without a user (auth off) there is no "me": 404.
/// </summary>
public sealed class GetMyCustomerQueryHandler(ICustomerQueryRepository repository, ICurrentCaller caller)
    : IRequestHandler<GetMyCustomerQuery, Result<CustomerQueryModel>>
{
    public async Task<Result<CustomerQueryModel>> Handle(GetMyCustomerQuery request, CancellationToken cancellationToken)
    {
        if (caller.UserId is not { } userId)
        {
            return Result<CustomerQueryModel>.NotFound("There is no signed-in user, so there is no customer of theirs.");
        }

        var customer = await repository.GetByOwnerAsync(userId, cancellationToken);

        return customer is null
            ? Result<CustomerQueryModel>.NotFound("You have no customer record (yet).")
            : Result<CustomerQueryModel>.Success(customer);
    }
}
