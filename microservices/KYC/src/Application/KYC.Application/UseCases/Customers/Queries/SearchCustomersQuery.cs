using KYC.Application.UseCases.Customers.DTOs;
using KYC.Domain.Enums;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Queries;

/// <summary>Full-text search over customer names, optionally filtered by status, one page at a time.</summary>
public sealed record SearchCustomersQuery(
    string Query,
    string? Status = null,
    int Page = SearchCustomersQuery.DefaultPage,
    int PageSize = SearchCustomersQuery.DefaultPageSize)
    : IRequest<Result<CustomerSearchResults>>
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxQueryLength = 100;

    /// <summary>Deepest hit a client can page to (Elasticsearch's default <c>index.max_result_window</c>).</summary>
    public const int MaxResultWindow = 10_000;

    /// <summary>The status name as indexed (<c>Pending</c>, <c>Verified</c>, <c>Rejected</c>), matched ignoring case; null if unknown.</summary>
    public static string? NormaliseStatus(string? status) =>
        Enum.GetNames<KYCStatus>().FirstOrDefault(name => string.Equals(name, status?.Trim(), StringComparison.OrdinalIgnoreCase));
}
