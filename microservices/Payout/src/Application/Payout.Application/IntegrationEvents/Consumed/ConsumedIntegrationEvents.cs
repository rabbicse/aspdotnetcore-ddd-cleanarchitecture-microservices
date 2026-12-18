using Mehedi.EventBus;

namespace Payout.Application.IntegrationEvents.Consumed;

// Payout's copies of the events it consumes. Services share no code: these records follow the wire names and payloads
// in docs/events.md. Events on the topics that are not declared here are skipped by the dispatcher.

/// <summary><c>wallet.payout-requested.v1</c> on <c>payout.requests</c>: pay the withdrawal out. <c>withdrawalId</c> is
/// the idempotency key (a duplicate request is ignored).</summary>
[EventName("wallet.payout-requested.v1")]
public sealed record PayoutRequestedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string BeneficiaryRef) : IntegrationEvent;

/// <summary>
/// <c>partners.bank-payment-accepted.v1</c> on <c>partners.bank-payment-results</c>: the bank paid. Definitive for the
/// key, so it is applied whatever <paramref name="Attempt"/> (the attempt it was first given for) says.
/// </summary>
[EventName("partners.bank-payment-accepted.v1")]
public sealed record BankPaymentAcceptedIntegrationEvent(Guid PayoutId, int Attempt, string BankReference) : IntegrationEvent;

/// <summary><c>partners.bank-payment-declined.v1</c>: the bank refused for good (<paramref name="Code"/>, e.g. <c>account-closed</c>).</summary>
[EventName("partners.bank-payment-declined.v1")]
public sealed record BankPaymentDeclinedIntegrationEvent(Guid PayoutId, int Attempt, string Code) : IntegrationEvent;

/// <summary><c>partners.bank-payment-unavailable.v1</c>: the bank did not process <paramref name="Attempt"/> (a 503). Holds for that attempt only.</summary>
[EventName("partners.bank-payment-unavailable.v1")]
public sealed record BankPaymentUnavailableIntegrationEvent(Guid PayoutId, int Attempt, string Code) : IntegrationEvent;
