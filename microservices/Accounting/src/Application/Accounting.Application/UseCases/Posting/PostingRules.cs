using Accounting.Application.IntegrationEvents.Consumed;
using Accounting.Domain.Journal;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Application.UseCases.Posting;

/// <summary>
/// The posting rules: what each consumed event writes to the general ledger (the table in the README). Pure functions,
/// one per event, so every rule is unit-tested on its own.
/// </summary>
/// <remarks>
/// Customer money is followed per wallet (the line's wallet id is the sub-ledger), so a transfer moves money between two
/// customers' sub-ledgers without changing the total owed to customers. Wallet's balance (holds included) is
/// <c>customer-wallets + customer-holds</c> of that wallet. Payout's events carry no amount: <c>payout.succeeded.v1</c>
/// records the outcome, and the bank leg is posted with the amount of the withdrawal's own entries (see
/// <see cref="RecordAccountingEventCommandHandler"/>).
/// </remarks>
public static class PostingRules
{
    /// <summary>Top-up: the card gateway owes us, we owe the customer. Dr card-clearing / Cr customer-wallets.</summary>
    public static RecordAccountingEventCommand For(WalletToppedUpIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.topped-up.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.TopUp, e.TopUpId, e.Currency,
                $"Top-up {e.TopUpId} to wallet {e.WalletId}",
                [LineDraft.Debit(CardClearing, e.Amount), LineDraft.Credit(CustomerWallets, e.Amount, e.WalletId)]),
            BalanceReport: new WalletBalanceReportDraft(e.TopUpId, e.WalletId, e.Balance, e.Currency));
    }

    /// <summary>Transfer accepted: the sender's money goes on hold. Dr customer-wallets / Cr customer-holds (sender).</summary>
    public static RecordAccountingEventCommand For(TransferScreeningRequestedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-screening-requested.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.TransferHold, e.TransferId, e.Currency,
                $"Transfer {e.TransferId}: hold on wallet {e.SenderWalletId}",
                [LineDraft.Debit(CustomerWallets, e.Amount, e.SenderWalletId), LineDraft.Credit(CustomerHolds, e.Amount, e.SenderWalletId)]));
    }

    /// <summary>Transfer posted: the sender's hold is captured, the recipient credited. Dr customer-holds (sender) /
    /// Cr customer-wallets (recipient). Total owed to customers is unchanged.</summary>
    public static RecordAccountingEventCommand For(TransferCompletedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-completed.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.TransferCompleted, e.TransferId, e.Currency,
                $"Transfer {e.TransferId}: wallet {e.SenderWalletId} to wallet {e.RecipientWalletId}",
                [LineDraft.Debit(CustomerHolds, e.Amount, e.SenderWalletId), LineDraft.Credit(CustomerWallets, e.Amount, e.RecipientWalletId)],
                ConflictsWith: [EntryKind.TransferReleased]));
    }

    /// <summary>Transfer flagged: the hold goes back to the sender. Dr customer-holds / Cr customer-wallets (sender).</summary>
    public static RecordAccountingEventCommand For(TransferRejectedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.transfer-rejected.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.TransferReleased, e.TransferId, e.Currency,
                $"Transfer {e.TransferId} rejected ({e.ReasonCode}): hold released on wallet {e.SenderWalletId}",
                [LineDraft.Debit(CustomerHolds, e.Amount, e.SenderWalletId), LineDraft.Credit(CustomerWallets, e.Amount, e.SenderWalletId)],
                ConflictsWith: [EntryKind.TransferCompleted]));
    }

    /// <summary>Withdrawal accepted: the money goes on hold. Dr customer-wallets / Cr customer-holds.</summary>
    public static RecordAccountingEventCommand For(PayoutRequestedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.payout-requested.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.WithdrawalHold, e.WithdrawalId, e.Currency,
                $"Withdrawal {e.WithdrawalId}: hold on wallet {e.WalletId}",
                [LineDraft.Debit(CustomerWallets, e.Amount, e.WalletId), LineDraft.Credit(CustomerHolds, e.Amount, e.WalletId)]),
            SettleWithdrawalId: e.WithdrawalId);
    }

    /// <summary>Wallet captured the withdrawal's hold: the money leaves the customer for the payout. Dr customer-holds /
    /// Cr payout-clearing (cleared by the bank leg of <c>payout.succeeded.v1</c>).</summary>
    public static RecordAccountingEventCommand For(WithdrawalCompletedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.withdrawal-completed.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.WithdrawalCompleted, e.WithdrawalId, e.Currency,
                $"Withdrawal {e.WithdrawalId}: hold captured on wallet {e.WalletId}",
                [LineDraft.Debit(CustomerHolds, e.Amount, e.WalletId), LineDraft.Credit(PayoutClearing, e.Amount)],
                ConflictsWith: [EntryKind.WithdrawalReleased]),
            SettleWithdrawalId: e.WithdrawalId);
    }

    /// <summary>The payout failed: the hold goes back to the customer. Dr customer-holds / Cr customer-wallets.</summary>
    public static RecordAccountingEventCommand For(WithdrawalFailedIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "wallet.withdrawal-failed.v1", eventId, e.OccurredOnUtc,
            Posting: new PostingDraft(EntryKind.WithdrawalReleased, e.WithdrawalId, e.Currency,
                $"Withdrawal {e.WithdrawalId} failed ({e.ReasonCode}): hold released on wallet {e.WalletId}",
                [LineDraft.Debit(CustomerHolds, e.Amount, e.WalletId), LineDraft.Credit(CustomerWallets, e.Amount, e.WalletId)],
                ConflictsWith: [EntryKind.WithdrawalCompleted]),
            SettleWithdrawalId: e.WithdrawalId);
    }

    /// <summary>The bank paid: recorded, then Dr payout-clearing / Cr bank-settlement once the amount is known.</summary>
    public static RecordAccountingEventCommand For(PayoutSucceededIntegrationEvent e, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new RecordAccountingEventCommand(
            "payout.succeeded.v1", eventId, e.OccurredOnUtc,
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

    /// <summary>The bank leg of a confirmed payout: Dr payout-clearing / Cr bank-settlement.</summary>
    public static PostingDraft PayoutSettlement(Guid withdrawalId, long amount, string currency) =>
        new(EntryKind.PayoutSettled, withdrawalId, currency, $"Withdrawal {withdrawalId}: paid out by the bank",
            [LineDraft.Debit(PayoutClearing, amount), LineDraft.Credit(BankSettlement, amount)]);
}
