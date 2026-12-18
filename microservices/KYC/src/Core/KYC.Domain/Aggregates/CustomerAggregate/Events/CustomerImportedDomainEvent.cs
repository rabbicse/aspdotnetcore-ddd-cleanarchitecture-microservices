using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// The customer's complete state, copied from the relational tables that held customers before they were event sourced
/// (the one-off import, ADR 0006). Replaces whatever the stream said before it. Internal: never published.
/// </summary>
/// <param name="Id">The customer id (the aggregate id).</param>
/// <param name="Documents">The documents, in the order they were requested.</param>
/// <param name="OccurredOn">When the import ran.</param>
public sealed record CustomerImportedDomainEvent(
    Guid Id,
    string FirstName,
    string LastName,
    DateOnly Dob,
    Address Address,
    KYCStatus Status,
    string? RejectionReason,
    bool IsDeleted,
    string? OwnerId,
    DateTime? DetailsChangedAt,
    IReadOnlyList<ImportedDocument> Documents,
    DateTime OccurredOn) : DomainEvent(Id, OccurredOn);

/// <summary>A document as the import found it.</summary>
public sealed record ImportedDocument(
    Guid DocumentId, DocumentKind Kind, string ContentType, long Size, DocumentStatus Status, DateTime RequestedAt,
    DateTime? UploadedAt);
