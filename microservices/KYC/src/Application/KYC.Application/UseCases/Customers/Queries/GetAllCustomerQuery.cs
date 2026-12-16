using KYC.Application.UseCases.Customers.DTOs;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>One page of the customer list (<c>GET /api/customers</c>), served from the read model.</summary>
/// <param name="Page">1-based page number.</param>
/// <param name="PageSize">Customers per page, at most <see cref="MaxPageSize"/>.</param>
public sealed record GetAllCustomerQuery(
    int Page = GetAllCustomerQuery.DefaultPage,
    int PageSize = GetAllCustomerQuery.DefaultPageSize)
    : IRequest<Result<CustomerPage>>
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    /// <summary>Deepest page a client can ask for; keeps the read model's skip within range.</summary>
    public const int MaxPage = 100_000;
}
