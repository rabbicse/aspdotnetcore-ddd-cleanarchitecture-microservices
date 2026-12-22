using Mehedi.EventBus;

namespace Accounting.Application.IntegrationEvents.Consumed;

// Accounting's copies of the events it posts from. Services share no code: these records follow the wire names and
// payloads in docs/events.md, and declare only the fields Accounting reads. beneficiaryRef and bankReference are never
// declared, so they are never decoded. Events on these topics that are not declared here (wallet.opened.v1, screening
// requests of other kinds) are skipped by the dispatcher.

/// <summary><c>wallet.topped-up.v1</c> on <c>wallet.events</c>.</summary>
[EventName("wallet.topped-up.v1")]
public sealed record WalletToppedUpIntegrationEvent(
    Guid WalletId, Guid CustomerId, Guid TopUpId, long Amount, string Currency, long Balance) : IntegrationEvent;

/// <summary><c>wallet.transfer-screening-requested.v1</c> on <c>screening.requests</c>: the sender's funds are on hold.</summary>
[EventName("wallet.transfer-screening-requested.v1")]
public sealed record TransferScreeningRequestedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary><c>wallet.transfer-completed.v1</c> on <c>wallet.events</c>.</summary>
[EventName("wallet.transfer-completed.v1")]
public sealed record TransferCompletedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary><c>wallet.transfer-rejected.v1</c> on <c>wallet.events</c>: the hold was released.</summary>
[EventName("wallet.transfer-rejected.v1")]
public sealed record TransferRejectedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, long Amount, string Currency, string? ReasonCode = null)
    : IntegrationEvent;

/// <summary><c>wallet.payout-requested.v1</c> on <c>payout.requests</c>: the withdrawal's funds are on hold.</summary>
[EventName("wallet.payout-requested.v1")]
public sealed record PayoutRequestedIntegrationEvent(Guid WithdrawalId, Guid WalletId, long Amount, string Currency)
    : IntegrationEvent;

/// <summary><c>wallet.withdrawal-completed.v1</c> on <c>wallet.events</c>: Wallet captured the hold.</summary>
[EventName("wallet.withdrawal-completed.v1")]
public sealed record WithdrawalCompletedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency) : IntegrationEvent;

/// <summary><c>wallet.withdrawal-failed.v1</c> on <c>wallet.events</c>: the hold was released.</summary>
[EventName("wallet.withdrawal-failed.v1")]
public sealed record WithdrawalFailedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency, string? ReasonCode = null)
    : IntegrationEvent;

/// <summary><c>payout.succeeded.v1</c> on <c>payout.results</c>: the bank paid. No amount: see SettlementPolicy.</summary>
[EventName("payout.succeeded.v1")]
public sealed record PayoutSucceededIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts) : IntegrationEvent;

/// <summary><c>payout.failed.v1</c> on <c>payout.results</c>.</summary>
[EventName("payout.failed.v1")]
public sealed record PayoutFailedIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string? ReasonCode = null)
    : IntegrationEvent;
