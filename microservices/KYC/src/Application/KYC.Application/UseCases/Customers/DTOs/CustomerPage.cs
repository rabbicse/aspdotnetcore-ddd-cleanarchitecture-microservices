namespace KYC.Application.UseCases.Customers.DTOs;

/// <summary>One page of the customer list.</summary>
/// <param name="Total">How many customers there are in total (across all pages).</param>
/// <param name="Page">The 1-based page returned.</param>
/// <param name="PageSize">The requested page size.</param>
/// <param name="Items">The customers on this page, in a stable order (by id); empty past the last page.</param>
public sealed record CustomerPage(long Total, int Page, int PageSize, IReadOnlyList<CustomerQueryModel> Items);
