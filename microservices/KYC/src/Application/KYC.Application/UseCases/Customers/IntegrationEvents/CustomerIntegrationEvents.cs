using KYC.Application.Abstractions;

namespace KYC.Application.UseCases.Customers.IntegrationEvents;

// The events KYC publishes to topic "kyc.customers". They are the public contract of the service (docs/events.md).
// Personal data stays inside KYC: no birth date, no address, and no rejection reason.
// All of a customer's events share its id as partition key, so consumers see them in order.

/// <summary>A customer registered; verification is pending.</summary>
[IntegrationEventName("kyc.customer-created.v1")]
public sealed record CustomerCreatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : IntegrationEvent
{
    public override Guid GetPartitionKey() => CustomerId;
}

/// <summary>A customer's details changed. The customer is Pending again, so it must be re-verified.</summary>
[IntegrationEventName("kyc.customer-updated.v1")]
public sealed record CustomerUpdatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : IntegrationEvent
{
    public override Guid GetPartitionKey() => CustomerId;
}

/// <summary>A customer passed verification.</summary>
[IntegrationEventName("kyc.customer-verified.v1")]
public sealed record CustomerVerifiedIntegrationEvent(Guid CustomerId) : IntegrationEvent
{
    public override Guid GetPartitionKey() => CustomerId;
}

/// <summary>A customer failed verification.</summary>
[IntegrationEventName("kyc.customer-rejected.v1")]
public sealed record CustomerRejectedIntegrationEvent(Guid CustomerId) : IntegrationEvent
{
    public override Guid GetPartitionKey() => CustomerId;
}

/// <summary>A customer was deleted; consumers should forget it.</summary>
[IntegrationEventName("kyc.customer-deleted.v1")]
public sealed record CustomerDeletedIntegrationEvent(Guid CustomerId) : IntegrationEvent
{
    public override Guid GetPartitionKey() => CustomerId;
}
