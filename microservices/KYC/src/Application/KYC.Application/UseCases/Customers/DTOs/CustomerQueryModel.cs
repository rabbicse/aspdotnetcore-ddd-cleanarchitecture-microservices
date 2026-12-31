using System.Text.Json.Serialization;
using Mehedi.Core.SharedKernel;

namespace KYC.Application.UseCases.Customers.DTOs;

/// <summary>The customer as the read side (MongoDB, the DistCache cache, API responses) sees it. Built by projecting domain events.</summary>
public class CustomerQueryModel : IQueryModel<Guid>
{
    public const string Pending = "Pending";

    public CustomerQueryModel(Guid id, string firstName, string lastName, DateTime dob, string status = Pending)
    {
        Id = id;
        FirstName = firstName;
        LastName = lastName;
        Dob = dob;
        Status = status;
    }

    private CustomerQueryModel()
    {
        FirstName = string.Empty;
        LastName = string.Empty;
        Status = Pending;
    }

    public Guid Id { get; private init; }
    public string FirstName { get; private init; }
    public string LastName { get; private init; }
    public DateTime Dob { get; private init; }

    /// <summary>KYC verification status: <c>Pending</c>, <c>Verified</c> or <c>Rejected</c>.</summary>
    public string Status { get; private set; }

    /// <summary>Why verification failed; only set when <see cref="Status"/> is <c>Rejected</c>.</summary>
    /// <remarks>
    /// A property rather than a constructor argument on purpose: the MongoDB mapping omits null values,
    /// and a constructor argument that is missing from the stored document cannot be satisfied. Its setter is public
    /// because the cache reads entries back from JSON, which drops a privately set property.
    /// </remarks>
    public string? RejectionReason { get; init; }

    /// <summary>
    /// The user the customer belongs to (the token <c>sub</c> of whoever registered it); null when it was registered
    /// without authentication. Ownership checks on the read side compare the caller with this.
    /// </summary>
    public string? OwnerId { get; init; }

    /// <summary>The customer's uploaded documents (metadata only; download one through its download URL).</summary>
    public IReadOnlyList<CustomerDocumentQueryModel> Documents { get; init; } = [];

    /// <summary>
    /// While <see cref="Status"/> is <c>Pending</c>: since when (UTC), i.e. when the details now on file were
    /// submitted; null otherwise, and for customers registered before this was recorded. Read by KYC.Worker's
    /// stuck-onboarding count (<c>kyc.customers.pending.*</c>, alert <c>CustomersStuckPending</c>); not part of the
    /// HTTP responses.
    /// </summary>
    [JsonIgnore]
    public DateTime? PendingSince { get; init; }

    public string FullName => (FirstName + " " + LastName).Trim();

    /// <summary>A copy with a new verification outcome.</summary>
    public CustomerQueryModel WithStatus(string status, string? rejectionReason = null) =>
        new(Id, FirstName, LastName, Dob, status) {
            RejectionReason = rejectionReason,
            Documents = Documents,
            OwnerId = OwnerId,
            PendingSince = status == Pending ? PendingSince : null,
        };
}

/// <summary>An uploaded customer document on the read side.</summary>
/// <param name="Kind"><c>IdentityDocument</c>, <c>Selfie</c> or <c>ProofOfAddress</c>.</param>
/// <param name="UploadedAt">When the upload was confirmed (UTC).</param>
public sealed record CustomerDocumentQueryModel(Guid DocumentId, string Kind, string ContentType, long Size, DateTime UploadedAt);
