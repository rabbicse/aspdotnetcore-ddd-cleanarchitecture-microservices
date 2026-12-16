using KYC.Domain.Enums;
using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a customer asks to upload a document. The file is not stored yet.</summary>
/// <param name="Id">The customer id (the aggregate id).</param>
public sealed record CustomerDocumentUploadRequestedDomainEvent(
    Guid Id, Guid DocumentId, DocumentKind Kind, string ContentType, long Size, DateTime OccurredOn)
    : DomainEvent(Id, OccurredOn);

/// <summary>Raised when a requested document is confirmed in storage.</summary>
/// <param name="Id">The customer id (the aggregate id).</param>
public sealed record CustomerDocumentUploadedDomainEvent(Guid Id, Guid DocumentId, DocumentKind Kind, DateTime OccurredOn)
    : DomainEvent(Id, OccurredOn);
