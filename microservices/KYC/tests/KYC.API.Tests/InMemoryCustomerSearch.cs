using System.Collections.Concurrent;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;

namespace KYC.API.Tests;

/// <summary>
/// Stands in for Elasticsearch in the API tests: a case-insensitive substring match over the factory's read model.
/// It proves the HTTP contract (binding, validation, paging, status filter, JSON shape), not relevance; relevance and
/// fuzziness are covered by the Elasticsearch integration tests.
/// </summary>
public sealed class InMemoryCustomerSearch(ConcurrentDictionary<Guid, CustomerQueryModel> customers) : ICustomerSearch
{
    /// <summary>When set, every search fails as if Elasticsearch were down.</summary>
    public bool Unavailable { get; set; }

    public Task<CustomerSearchResults> SearchAsync(
        string query, string? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            throw new CustomerSearchUnavailableException("Elasticsearch is down (test).");
        }

        var matches = customers.Values
            .Where(customer => customer.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Where(customer => status is null || customer.Status == status)
            .OrderBy(customer => customer.FullName, StringComparer.Ordinal)
            .ToList();

        var hits = matches
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(customer => new CustomerSearchHit(customer.Id, customer.FullName, customer.Status, 1.0, []))
            .ToList();

        return Task.FromResult(new CustomerSearchResults(matches.Count, page, pageSize, hits));
    }
}
