namespace KYC.Search.Elasticsearch.Infrastructure.Index;

/// <summary>The write side of the customer search index, used by the projection.</summary>
public interface ICustomerSearchIndex
{
    /// <summary>Creates the versioned index and its alias if they do not exist yet. Safe to call repeatedly.</summary>
    Task EnsureIndexAsync(CancellationToken cancellationToken);

    /// <summary>Creates or replaces the customer's document.</summary>
    Task UpsertAsync(CustomerSearchDocument document, CancellationToken cancellationToken);

    /// <summary>Changes only the status of an indexed customer.</summary>
    /// <returns><see langword="false"/> if the customer is not in the index.</returns>
    Task<bool> UpdateStatusAsync(Guid id, string status, DateTime updatedOn, CancellationToken cancellationToken);

    /// <summary>Removes the customer's document. Removing a customer that is not indexed is not an error.</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
}
