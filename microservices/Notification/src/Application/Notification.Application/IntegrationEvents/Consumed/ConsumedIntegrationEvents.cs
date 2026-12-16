using Mehedi.EventBus;

namespace Notification.Application.IntegrationEvents.Consumed;

// Notification's copies of the events it consumes. Services share no code: these records follow the wire names and
// payloads in docs/events.md. Events on these topics that are not declared here are skipped by the dispatcher.
// No event carries a name or an email: Notification derives a fake address from the customer id.

/// <summary><c>kyc.customer-rejected.v1</c> on <c>kyc.customers</c>: send "rejected".</summary>
[EventName("kyc.customer-rejected.v1")]
public sealed record CustomerRejectedIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary><c>wallet.opened.v1</c> on <c>wallet.events</c>: send "welcome".</summary>
[EventName("wallet.opened.v1")]
public sealed record WalletOpenedIntegrationEvent(Guid WalletId, Guid CustomerId, string Currency) : IntegrationEvent;

/// <summary><c>wallet.topped-up.v1</c> on <c>wallet.events</c>.</summary>
[EventName("wallet.topped-up.v1")]
public sealed record WalletToppedUpIntegrationEvent(
    Guid WalletId, Guid CustomerId, Guid TopUpId, long Amount, string Currency, long Balance) : IntegrationEvent;

/// <summary><c>wallet.transfer-completed.v1</c> on <c>wallet.events</c>: tell the sender and the recipient.</summary>
[EventName("wallet.transfer-completed.v1")]
public sealed record TransferCompletedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;

/// <summary><c>wallet.transfer-rejected.v1</c> on <c>wallet.events</c>: tell the sender.</summary>
[EventName("wallet.transfer-rejected.v1")]
public sealed record TransferRejectedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;

/// <summary><c>wallet.withdrawal-completed.v1</c> on <c>wallet.events</c>.</summary>
[EventName("wallet.withdrawal-completed.v1")]
public sealed record WithdrawalCompletedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency) : IntegrationEvent;

/// <summary><c>wallet.withdrawal-failed.v1</c> on <c>wallet.events</c>.</summary>
[EventName("wallet.withdrawal-failed.v1")]
public sealed record WithdrawalFailedIntegrationEvent(
    Guid WithdrawalId, Guid WalletId, Guid CustomerId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;
