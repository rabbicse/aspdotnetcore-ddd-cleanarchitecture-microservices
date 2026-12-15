namespace KYC.Application.UseCases.Customers.DTOs;

/// <summary>One page of customer search hits.</summary>
/// <param name="Total">How many customers match in total (across all pages).</param>
/// <param name="Page">The 1-based page returned.</param>
/// <param name="PageSize">The requested page size.</param>
/// <param name="Hits">The hits on this page, best match first.</param>
public sealed record CustomerSearchResults(long Total, int Page, int PageSize, IReadOnlyList<CustomerSearchHit> Hits)
{
    public static CustomerSearchResults Empty(int page, int pageSize) => new(0, page, pageSize, []);
}

/// <summary>A customer that matched a search.</summary>
/// <param name="Id">The customer id; fetch the full record with <c>GET /api/customers/{id}</c>.</param>
/// <param name="FullName">First and last name.</param>
/// <param name="Status">KYC verification status.</param>
/// <param name="Score">Relevance score (higher is better); only meaningful within one result set.</param>
/// <param name="Highlights">Matched name fragments with the matching part wrapped in <c>&lt;em&gt;</c>.</param>
public sealed record CustomerSearchHit(
    Guid Id,
    string FullName,
    string Status,
    double? Score,
    IReadOnlyList<string> Highlights);
