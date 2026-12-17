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
