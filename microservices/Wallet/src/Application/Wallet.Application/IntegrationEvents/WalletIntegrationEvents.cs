using Mehedi.EventBus;

namespace Wallet.Application.IntegrationEvents;

// The events Wallet publishes: its public contract (docs/events.md). Ids, amounts (long, minor units), currencies,
// reason codes and times only: no personal data. WalletIntegrationEventMapper maps the aggregates' domain events to
// them; the unit of work stages them in the outbox in the same transaction as the state change.

/// <summary>A wallet was opened for a verified customer, balance zero. Topic <c>wallet.events</c>, key walletId.</summary>
[EventName("wallet.opened.v1")]
public sealed record WalletOpenedIntegrationEvent(Guid WalletId, Guid CustomerId, string Currency) : IntegrationEvent;

/// <summary>A top-up was credited. Topic <c>wallet.events</c>, key walletId.</summary>
[EventName("wallet.topped-up.v1")]
public sealed record WalletToppedUpIntegrationEvent(
    Guid WalletId, Guid CustomerId, Guid TopUpId, long Amount, string Currency, long Balance) : IntegrationEvent;

/// <summary>The card gateway declined a top-up; nothing was credited. Topic <c>wallet.events</c>, key walletId.</summary>
[EventName("wallet.top-up-declined.v1")]
public sealed record TopUpDeclinedIntegrationEvent(
    Guid WalletId, Guid CustomerId, Guid TopUpId, long Amount, string Currency, string ReasonCode) : IntegrationEvent;

/// <summary>A transfer was posted to both wallets. Topic <c>wallet.events</c>, key senderWalletId.</summary>
[EventName("wallet.transfer-completed.v1")]
public sealed record TransferCompletedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary>Screening flagged a transfer; the hold was released. Topic <c>wallet.events</c>, key senderWalletId.</summary>
[EventName("wallet.transfer-rejected.v1")]
public sealed record TransferRejectedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;

/// <summary>The bank paid out; the hold was captured. Topic <c>wallet.events</c>, key walletId.</summary>
[EventName("wallet.withdrawal-completed.v1")]
public sealed record WithdrawalCompletedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency) : IntegrationEvent;

/// <summary>The payout failed; the hold was released. Topic <c>wallet.events</c>, key walletId.</summary>
[EventName("wallet.withdrawal-failed.v1")]
public sealed record WithdrawalFailedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;

/// <summary>A transfer was accepted and the sender's funds are on hold. Topic <c>screening.requests</c>, key transferId.</summary>
[EventName("wallet.transfer-screening-requested.v1")]
public sealed record TransferScreeningRequestedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary>A withdrawal was accepted and the funds are on hold. Topic <c>payout.requests</c>, key withdrawalId.</summary>
[EventName("wallet.payout-requested.v1")]
public sealed record PayoutRequestedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string BeneficiaryRef) : IntegrationEvent;

/// <summary>
/// A top-up was accepted; the card gateway (Partners) must charge it. Topic <c>partners.card-charge-requests</c>, key
/// topUpId, which is also the gateway's idempotency key. Sent again (a new event id, the same payload) for a top-up the
/// gateway has not answered within <c>Sagas:TopUpResendAfter</c>.
/// </summary>
[EventName("wallet.card-charge-requested.v1")]
public sealed record CardChargeRequestedIntegrationEvent(Guid TopUpId, Guid WalletId, long Amount, string Currency)
    : IntegrationEvent;

// The two legs of a transfer that settles across shards (docs/design/11-postgres-sharding-plan.md, section 4), on
// wallet.transfer-legs. Wallet is both producer and consumer: the sender's shard asks, the recipient's shard answers.
// Other services may read them (ids, amounts and reason codes only) but need not: wallet.transfer-completed.v1 and
// wallet.transfer-rejected.v1 stay the outcome.

/// <summary>
/// The sender was debited into the sender's shard's clearing account; the recipient's shard must credit the recipient.
/// Topic <c>wallet.transfer-legs</c>, key recipientCustomerId (the recipient's shard). Sent again (a new event id, the
/// same payload) while no answer arrives within <c>Sagas:TransferCreditResendAfter</c>.
/// </summary>
[EventName("wallet.transfer-credit-requested.v1")]
public sealed record TransferCreditRequestedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary>
/// The recipient's shard credited the recipient from its clearing account. Topic <c>wallet.transfer-legs</c>, key
/// senderCustomerId (the sender's shard completes the transfer).
/// </summary>
[EventName("wallet.transfer-credited.v1")]
public sealed record TransferCreditedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary>
/// The recipient's wallet could not receive the transfer (suspended or closed since it was accepted): nothing was
/// credited. Topic <c>wallet.transfer-legs</c>, key senderCustomerId (the sender's shard refunds the sender).
/// </summary>
[EventName("wallet.transfer-credit-refused.v1")]
public sealed record TransferCreditRefusedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency, string ReasonCode) : IntegrationEvent;
