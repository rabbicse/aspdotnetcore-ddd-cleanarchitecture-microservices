using KYC.Domain.Aggregates.CustomerAggregate;

namespace KYC.Application.UseCases.Customers.Projections;

/// <summary>A customer's current state as the write model holds it, flattened for the projections.</summary>
/// <remarks>Read-side models are rebuilt from this, never from the event alone: events carry no personal data.</remarks>
public sealed record CustomerSnapshot(
    Guid Id,
    string FirstName,
    string LastName,
    DateOnly DateOfBirth,
    string Status,
    string? RejectionReason,
    string? City,
    string? Country,
    bool IsDeleted)
{
    public static CustomerSnapshot From(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);

        return new CustomerSnapshot(
            customer.Id,
            customer.Name.FirstName,
            customer.Name.LastName,
            customer.DateOfBirth.Value,
            customer.Status.ToString(),
            customer.RejectionReason,
            NullIfBlank(customer.Address.City),
            NullIfBlank(customer.Address.Country),
            customer.IsDeleted);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
