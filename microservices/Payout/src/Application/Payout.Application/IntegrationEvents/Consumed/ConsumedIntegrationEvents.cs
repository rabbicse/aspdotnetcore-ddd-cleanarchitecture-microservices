using Mehedi.EventBus;

namespace Payout.Application.IntegrationEvents.Consumed;

// Payout's copy of the event it consumes. Services share no code: this record follows the wire name and payload in
// docs/events.md. Events on the topic that are not declared here are skipped by the dispatcher.

/// <summary><c>wallet.payout-requested.v1</c> on <c>payout.requests</c>: pay the withdrawal out. <c>withdrawalId</c> is
/// the idempotency key (a duplicate request is ignored).</summary>
[EventName("wallet.payout-requested.v1")]
public sealed record PayoutRequestedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string BeneficiaryRef) : IntegrationEvent;
