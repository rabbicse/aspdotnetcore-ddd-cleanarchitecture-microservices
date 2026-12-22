using Accounting.Application.UseCases.Posting;
using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;

namespace Accounting.Application.IntegrationEvents.Consumed;

/// <summary>
/// Translates each consumed event into one <see cref="RecordAccountingEventCommand"/>: its payload into the domain's
/// inputs (ids, <see cref="Money"/>), and the entry <see cref="PostingPolicy"/> drafts for it. No accounting decision is
/// made here: which accounts a fact posts to is the policy's, whether it may be posted (duplicates, contradictions) and
/// when a payout is settled are decided by the handler's domain policies.
/// </summary>
/// <remarks>An amount or currency the domain refuses throws <see cref="Domain.SeedWork.DomainException"/>: the
/// transport retries the message, then dead-letters it to <c>accounting.dlq</c>, as before.</remarks>
public static class AccountingEventTranslator
{
    public static RecordAccountingEventCommand For(WalletToppedUpIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.topped-up.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.TopUp(e.TopUpId, e.WalletId, Money.Create(e.Amount, e.Currency)),
            BalanceReport: new WalletBalanceReportDraft(e.TopUpId, e.WalletId, Money.Create(e.Balance, e.Currency)));
    }

    public static RecordAccountingEventCommand For(TransferScreeningRequestedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-screening-requested.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.TransferHold(e.TransferId, e.SenderWalletId, Money.Create(e.Amount, e.Currency)));
    }

    public static RecordAccountingEventCommand For(TransferCompletedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-completed.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.TransferCompleted(e.TransferId, e.SenderWalletId, e.RecipientWalletId, Money.Create(e.Amount, e.Currency)));
    }

    public static RecordAccountingEventCommand For(TransferRejectedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-rejected.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.TransferReleased(e.TransferId, e.SenderWalletId, Money.Create(e.Amount, e.Currency), e.ReasonCode));
    }

    /// <summary>The withdrawal's hold; it may complete a payout confirmed before its amount was known.</summary>
    public static RecordAccountingEventCommand For(PayoutRequestedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.payout-requested.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.WithdrawalHold(e.WithdrawalId, e.WalletId, Money.Create(e.Amount, e.Currency)),
            SettleWithdrawalId: e.WithdrawalId);
    }

    public static RecordAccountingEventCommand For(WithdrawalCompletedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.withdrawal-completed.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.WithdrawalCompleted(e.WithdrawalId, e.WalletId, Money.Create(e.Amount, e.Currency)),
            SettleWithdrawalId: e.WithdrawalId);
    }

    public static RecordAccountingEventCommand For(WithdrawalFailedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.withdrawal-failed.v1", eventId, e.OccurredOnUtc,
            Posting: PostingPolicy.WithdrawalReleased(e.WithdrawalId, e.WalletId, Money.Create(e.Amount, e.Currency), e.ReasonCode),
            SettleWithdrawalId: e.WithdrawalId);
    }

    /// <summary>The bank paid: recorded, then settled once the amount is known (<see cref="Domain.Settlements.SettlementPolicy"/>).</summary>
    public static RecordAccountingEventCommand For(PayoutSucceededIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            RecordAccountingEventCommandHandler.PayoutSucceededEvent, eventId, e.OccurredOnUtc,
            PayoutOutcome: new PayoutOutcomeDraft(e.WithdrawalId, e.PayoutId, Succeeded: true, ReasonCode: null),
            SettleWithdrawalId: e.WithdrawalId);
    }

    /// <summary>The payout failed: recorded for the reconciliation; no entry (Wallet's <c>wallet.withdrawal-failed.v1</c>
    /// releases the hold).</summary>
    public static RecordAccountingEventCommand For(PayoutFailedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "payout.failed.v1", eventId, e.OccurredOnUtc,
            PayoutOutcome: new PayoutOutcomeDraft(e.WithdrawalId, e.PayoutId, Succeeded: false, e.ReasonCode));
    }
}
