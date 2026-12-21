using Mehedi.EventBus;

namespace Wallet.Application.IntegrationEvents.Consumed;

// Wallet's copies of the events it consumes. Services share no code: these records follow the wire names and payloads
// in docs/events.md, and Wallet only declares the fields it reads. Events on these topics that are not declared here
// are skipped by the dispatcher.

/// <summary>
/// <c>kyc.customer-verified.v1</c> on <c>kyc.customers</c>: Wallet opens a wallet for the customer, owned by
/// <paramref name="OwnerId"/> (the Chabi subject that registered the customer; null when it has none or the event
/// predates the field).
/// </summary>
[EventName("kyc.customer-verified.v1")]
public sealed record CustomerVerifiedIntegrationEvent(Guid CustomerId, string? OwnerId = null) : IntegrationEvent;

/// <summary>
/// <c>kyc.customer-updated.v1</c> on <c>kyc.customers</c>: the customer is Pending again, so their wallet is suspended
/// until the next verification. The payload also carries the name: Wallet declares only the id, so the name is never
/// read nor stored here.
/// </summary>
[EventName("kyc.customer-updated.v1")]
public sealed record CustomerUpdatedIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary><c>kyc.customer-rejected.v1</c> on <c>kyc.customers</c>: the customer's wallet is suspended.</summary>
[EventName("kyc.customer-rejected.v1")]
public sealed record CustomerRejectedIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary><c>kyc.customer-deleted.v1</c> on <c>kyc.customers</c>: the customer's wallet is closed for good.</summary>
[EventName("kyc.customer-deleted.v1")]
public sealed record CustomerDeletedIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary><c>screening.transfer-cleared.v1</c> on <c>screening.results</c>: the transfer can be posted.</summary>
[EventName("screening.transfer-cleared.v1")]
public sealed record TransferClearedIntegrationEvent(Guid ScreeningId, Guid TransferId) : IntegrationEvent;

/// <summary><c>screening.transfer-flagged.v1</c> on <c>screening.results</c>: the transfer is rejected (compensation).</summary>
[EventName("screening.transfer-flagged.v1")]
public sealed record TransferFlaggedIntegrationEvent(Guid ScreeningId, Guid TransferId, string ReasonCode)
    : IntegrationEvent;

/// <summary><c>payout.succeeded.v1</c> on <c>payout.results</c>: the withdrawal's hold is captured.</summary>
[EventName("payout.succeeded.v1")]
public sealed record PayoutSucceededIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string BankReference)
    : IntegrationEvent;

/// <summary><c>payout.failed.v1</c> on <c>payout.results</c>: the withdrawal's hold is released.</summary>
[EventName("payout.failed.v1")]
public sealed record PayoutFailedIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string ReasonCode)
    : IntegrationEvent;

/// <summary><c>partners.card-charge-approved.v1</c> on <c>partners.card-charge-results</c>: the top-up is credited.</summary>
[EventName("partners.card-charge-approved.v1")]
public sealed record CardChargeApprovedIntegrationEvent(Guid TopUpId, long Amount, string Currency, string CardReference)
    : IntegrationEvent;

/// <summary><c>partners.card-charge-declined.v1</c> on <c>partners.card-charge-results</c>: the top-up is declined.</summary>
[EventName("partners.card-charge-declined.v1")]
public sealed record CardChargeDeclinedIntegrationEvent(Guid TopUpId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;
