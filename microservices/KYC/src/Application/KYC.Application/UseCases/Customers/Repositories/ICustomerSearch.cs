using KYC.Application.UseCases.Customers.DTOs;

namespace KYC.Application.UseCases.Customers.Repositories;

/// <summary>
/// Full-text search over customers (the search index, a second read model next to MongoDB).
/// Implemented by <c>KYC.Search.Elasticsearch.Infrastructure</c>.
/// </summary>
public interface ICustomerSearch
{
    /// <summary>Finds customers whose names match <paramref name="query"/> (typo tolerant, prefix aware), best match first.</summary>
    /// <param name="query">Free text, matched against first, last and full name.</param>
    /// <param name="status">Optional exact status filter (<c>Pending</c>, <c>Verified</c> or <c>Rejected</c>).</param>
    /// <param name="page">1-based page number.</param>
    /// <param name="pageSize">Hits per page.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="CustomerSearchUnavailableException">The search engine could not answer.</exception>
    Task<CustomerSearchResults> SearchAsync(
        string query, string? status, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>The search engine is unreachable or refused the request. Use cases report it as 503.</summary>
public sealed class CustomerSearchUnavailableException : Exception
{
    public CustomerSearchUnavailableException()
    {
    }

    public CustomerSearchUnavailableException(string message) : base(message)
    {
    }

    public CustomerSearchUnavailableException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
