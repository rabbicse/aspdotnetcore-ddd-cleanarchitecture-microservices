using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>
/// Searches the customer search index. Results are not cached: they depend on free text and the index is
/// itself the fast path. The index is eventually consistent with the write model (see docs/architecture.md).
/// </summary>
public sealed class SearchCustomersQueryHandler(ICustomerSearch search)
    : IRequestHandler<SearchCustomersQuery, Result<CustomerSearchResults>>
{
    public async Task<Result<CustomerSearchResults>> Handle(
        SearchCustomersQuery request,
        CancellationToken cancellationToken)
    {
        // The validator has already accepted the status; normalise its casing to the indexed value.
        var status = SearchCustomersQuery.NormaliseStatus(request.Status);

        try
        {
            var results = await search.SearchAsync(
                request.Query.Trim(), status, request.Page, request.PageSize, cancellationToken);

            return Result<CustomerSearchResults>.Success(results);
        }
        catch (CustomerSearchUnavailableException)
        {
            return Result<CustomerSearchResults>.Unavailable("Customer search is temporarily unavailable.");
        }
    }
}
