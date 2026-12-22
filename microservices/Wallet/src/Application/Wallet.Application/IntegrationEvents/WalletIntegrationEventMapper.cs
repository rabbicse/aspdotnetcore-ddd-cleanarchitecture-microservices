using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Wallet.Application.Abstractions;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.IntegrationEvents;

/// <summary>
/// Maps Wallet's domain events to the integration events it publishes (docs/events.md; see KYC's
/// CustomerIntegrationEventMapper). Keys are lower-case UUID strings (<see cref="Guid.ToString()"/>):
/// <c>wallet.events</c> by wallet id (the sender's for transfers), <c>screening.requests</c> by transfer id,
/// <c>payout.requests</c> by withdrawal id, <c>partners.card-charge-requests</c> by top-up id,
/// <c>wallet.transfer-legs</c> by the customer whose shard acts next (the recipient for a credit request, the sender
/// for its answers). A top-up's charge or a transfer's credit asked for again is the same event (a new event id). The
/// hold, transfer-received, transfer-refunded and wallet lifecycle (suspended, reactivated, closed) events stay internal.
/// </summary>
public sealed class WalletIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return domainEvent switch
        {
            WalletOpenedDomainEvent e => WalletEvent(e.WalletId,
                new WalletOpenedIntegrationEvent(e.WalletId, e.CustomerId, e.Currency), e),

            WalletToppedUpDomainEvent e => WalletEvent(e.WalletId,
                new WalletToppedUpIntegrationEvent(e.WalletId, e.CustomerId, e.TopUpId, e.Amount, e.Currency, e.Balance),
                e),

            TopUpRequestedDomainEvent e => Outgoing(WalletTopics.CardChargeRequests, e.TopUpId,
                new CardChargeRequestedIntegrationEvent(e.TopUpId, e.WalletId, e.Amount, e.Currency), e),

            TopUpChargeRequestedAgainDomainEvent e => Outgoing(WalletTopics.CardChargeRequests, e.TopUpId,
                new CardChargeRequestedIntegrationEvent(e.TopUpId, e.WalletId, e.Amount, e.Currency), e),

            TopUpDeclinedDomainEvent e => WalletEvent(e.WalletId,
                new TopUpDeclinedIntegrationEvent(e.WalletId, e.CustomerId, e.TopUpId, e.Amount, e.Currency, e.ReasonCode),
                e),

            TransferRequestedDomainEvent e => Outgoing(WalletTopics.ScreeningRequests, e.TransferId,
                new TransferScreeningRequestedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.RecipientWalletId, e.RecipientCustomerId,
                    e.Amount, e.Currency),
                e),

            TransferCompletedDomainEvent e => WalletEvent(e.SenderWalletId,
                new TransferCompletedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.RecipientWalletId, e.RecipientCustomerId,
                    e.Amount, e.Currency),
                e),

            TransferRejectedDomainEvent e => WalletEvent(e.SenderWalletId,
                new TransferRejectedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.Amount, e.Currency, e.ReasonCode),
                e),

            TransferCreditRequestedDomainEvent e => Outgoing(WalletTopics.TransferLegs, e.RecipientCustomerId,
                new TransferCreditRequestedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.RecipientWalletId, e.RecipientCustomerId,
                    e.Amount, e.Currency),
                e),

            TransferCreditedDomainEvent e => Outgoing(WalletTopics.TransferLegs, e.SenderCustomerId,
                new TransferCreditedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.RecipientWalletId, e.RecipientCustomerId,
                    e.Amount, e.Currency),
                e),

            TransferCreditRefusedDomainEvent e => Outgoing(WalletTopics.TransferLegs, e.SenderCustomerId,
                new TransferCreditRefusedIntegrationEvent(
                    e.TransferId, e.SenderWalletId, e.SenderCustomerId, e.RecipientWalletId, e.RecipientCustomerId,
                    e.Amount, e.Currency, e.ReasonCode),
                e),

            WithdrawalRequestedDomainEvent e => Outgoing(WalletTopics.PayoutRequests, e.WithdrawalId,
                new PayoutRequestedIntegrationEvent(e.WithdrawalId, e.WalletId, e.Amount, e.Currency, e.BankAccountRef),
                e),

            WithdrawalCompletedDomainEvent e => WalletEvent(e.WalletId,
                new WithdrawalCompletedIntegrationEvent(e.WithdrawalId, e.WalletId, e.CustomerId, e.Amount, e.Currency),
                e),

            WithdrawalFailedDomainEvent e => WalletEvent(e.WalletId,
                new WithdrawalFailedIntegrationEvent(
                    e.WithdrawalId, e.WalletId, e.CustomerId, e.Amount, e.Currency, e.ReasonCode),
                e),

            _ => null,
        };
    }

    private static OutgoingIntegrationEvent WalletEvent(Guid walletId, IntegrationEvent @event, BaseDomainEvent source) =>
        Outgoing(WalletTopics.WalletEvents, walletId, @event, source);

    // The integration event keeps the domain event's time, as in KYC: occurred-on is the business time (docs/events.md),
    // not the time the outbox row is written. Its id is new (Mehedi's BaseDomainEvent carries none) and stays with the
    // outbox row, so a redelivery repeats it.
    private static OutgoingIntegrationEvent Outgoing(string topic, Guid key, IntegrationEvent @event, BaseDomainEvent source) =>
        new(topic, key.ToString(), @event with { OccurredOnUtc = source.OccurredOn });
}
