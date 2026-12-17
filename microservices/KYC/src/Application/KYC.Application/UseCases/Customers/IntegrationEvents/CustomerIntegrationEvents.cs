using Mehedi.EventBus;

namespace KYC.Application.UseCases.Customers.IntegrationEvents;

// The events KYC publishes to topic "kyc.customers". They are the public contract of the service (docs/events.md).
// Ids, statuses and times only, with one exception: created and updated carry the name (FirstName, LastName) because
// Screening screens it. No other event may carry it, and none carries a birth date, address or rejection reason
// (ADR 0005, "Personal data in integration events"). Verified also carries the owner's id (the Chabi subject, a
// pseudonymous id) so Wallet can tie the wallet to its user; no other event carries it.
// All of a customer's events share its id as partition key, so consumers see them in order.

/// <summary>The topics KYC publishes to.</summary>
public static class KycTopics
{
    /// <summary>Every customer lifecycle event, keyed by customer id.</summary>
    public const string Customers = "kyc.customers";
}

/// <summary>The base of the customer events: each is about one customer.</summary>
public abstract record CustomerIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary>A customer registered; verification is pending.</summary>
[EventName("kyc.customer-created.v1")]
public sealed record CustomerCreatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : CustomerIntegrationEvent(CustomerId);

/// <summary>A customer's details changed. The customer is Pending again, so it must be re-verified.</summary>
[EventName("kyc.customer-updated.v1")]
public sealed record CustomerUpdatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : CustomerIntegrationEvent(CustomerId);

/// <summary>
/// A customer passed verification. <paramref name="OwnerId"/> is the Chabi subject (<c>sub</c>) that registered the
/// customer, null when it was registered with auth off. Added to v1 as an optional field: older events lack it.
/// </summary>
[EventName("kyc.customer-verified.v1")]
public sealed record CustomerVerifiedIntegrationEvent(Guid CustomerId, string? OwnerId = null)
    : CustomerIntegrationEvent(CustomerId);

/// <summary>A customer failed verification.</summary>
[EventName("kyc.customer-rejected.v1")]
public sealed record CustomerRejectedIntegrationEvent(Guid CustomerId) : CustomerIntegrationEvent(CustomerId);

/// <summary>
/// A customer document (identity document, selfie, proof of address) was uploaded and checked against what was
/// declared. Ids and the kind only: the file stays in KYC's storage.
/// </summary>
[EventName("kyc.customer-document-uploaded.v1")]
public sealed record CustomerDocumentUploadedIntegrationEvent(Guid CustomerId, Guid DocumentId, string Kind)
    : CustomerIntegrationEvent(CustomerId);

/// <summary>A customer was deleted; consumers should forget it.</summary>
[EventName("kyc.customer-deleted.v1")]
public sealed record CustomerDeletedIntegrationEvent(Guid CustomerId) : CustomerIntegrationEvent(CustomerId);
