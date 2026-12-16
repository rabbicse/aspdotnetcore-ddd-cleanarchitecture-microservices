using KYC.Application.UseCases.Customers.Projections;
using KYC.Search.Elasticsearch.Infrastructure.Index;

namespace KYC.Search.Elasticsearch.Infrastructure.Projections;

/// <summary>Keeps the customer search index equal to the write model's current state.</summary>
/// <remarks>Every operation is keyed by the customer id, so replaying an event is harmless.</remarks>
public sealed class SearchCustomerProjection(ICustomerSearchIndex index) : ICustomerProjection
{
    public Task ProjectAsync(CustomerProjectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.IsGone
            ? index.DeleteAsync(context.CustomerId, cancellationToken)
            : index.UpsertAsync(ToDocument(context.Customer!, context.Event.OccurredOnUtc), cancellationToken);
    }

    /// <summary>The search document of <paramref name="customer"/>. Only searchable fields are copied.</summary>
    public static CustomerSearchDocument ToDocument(CustomerSnapshot customer, DateTime updatedOn)
    {
        ArgumentNullException.ThrowIfNull(customer);

        return new CustomerSearchDocument
        {
            Id = customer.Id.ToString(),
            FirstName = customer.FirstName,
            LastName = customer.LastName,
            FullName = $"{customer.FirstName} {customer.LastName}".Trim(),
            Status = customer.Status,
            City = customer.City,
            Country = customer.Country,
            UpdatedOn = updatedOn,
        };
    }
}
