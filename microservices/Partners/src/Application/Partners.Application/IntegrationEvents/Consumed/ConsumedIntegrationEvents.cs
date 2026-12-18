using Mehedi.EventBus;

namespace Partners.Application.IntegrationEvents.Consumed;

// Partners' copies of the requests it consumes. Services share no code: these records follow the wire names and payloads
// in docs/events.md. Events on the topics that are not declared here are skipped by the dispatcher.

/// <summary>
/// <c>wallet.card-charge-requested.v1</c> on <c>partners.card-charge-requests</c>: charge the card for a top-up.
/// <c>topUpId</c> is the gateway's idempotency key.
/// </summary>
[EventName("wallet.card-charge-requested.v1")]
public sealed record CardChargeRequestedIntegrationEvent(Guid TopUpId, Guid WalletId, long Amount, string Currency)
    : IntegrationEvent;

/// <summary>
/// <c>payout.bank-payment-requested.v1</c> on <c>partners.bank-payment-requests</c>: one attempt of a payout.
/// <c>payoutId</c> is the bank's idempotency key, the same on every attempt. The beneficiary reference is never logged
/// nor stored.
/// </summary>
[EventName("payout.bank-payment-requested.v1")]
public sealed record BankPaymentRequestedIntegrationEvent(
    Guid PayoutId, int Attempt, long Amount, string Currency, string BeneficiaryRef) : IntegrationEvent;
