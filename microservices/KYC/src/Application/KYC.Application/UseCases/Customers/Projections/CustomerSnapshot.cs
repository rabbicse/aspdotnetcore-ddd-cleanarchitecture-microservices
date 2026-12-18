using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;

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
    /// <summary>The customer's uploaded documents (metadata only), oldest first. Pending uploads are left out.</summary>
    public IReadOnlyList<CustomerDocumentSnapshot> Documents { get; init; } = [];

    /// <summary>The owning user's id (token <c>sub</c>), or null. For ownership checks on the read side only.</summary>
    public string? OwnerId { get; init; }

    /// <summary>
    /// When the details on file were submitted (registration or the last update that changed them, UTC); null for
    /// customers registered before this was recorded. A pending customer has been waiting for screening since then.
    /// </summary>
    public DateTime? DetailsChangedAt { get; init; }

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
            customer.IsDeleted)
        {
            OwnerId = customer.OwnerId,
            DetailsChangedAt = customer.DetailsChangedAt,
            Documents = customer.Documents
                .Where(document => document.Status == DocumentStatus.Uploaded)
                .Select(document => new CustomerDocumentSnapshot(
                    document.Id, document.Kind.ToString(), document.ContentType, document.Size, document.UploadedAt!.Value))
                .ToList(),
        };
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>An uploaded customer document as the projections see it: metadata, never the file.</summary>
public sealed record CustomerDocumentSnapshot(Guid DocumentId, string Kind, string ContentType, long Size, DateTime UploadedAt);
