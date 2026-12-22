using Accounting.Domain.Monetary;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Domain.Journal;

/// <summary>
/// The posting policy: which accounts each business fact debits and credits (the table in the README), and which
/// outcomes of one transfer or withdrawal exclude each other. Pure functions on domain inputs, so every rule is
/// unit-tested on its own; the Application only translates consumed events into these calls.
/// </summary>
/// <remarks>
/// Customer money is followed per wallet (the line's wallet id is the sub-ledger), so a transfer moves money between two
/// customers' sub-ledgers without changing the total owed to customers. Wallet's balance (holds included) is
/// <c>customer-wallets + customer-holds</c> of that wallet. Payout's events carry no amount: the bank leg
/// (<see cref="PayoutSettled"/>) is drafted by <see cref="Settlements.SettlementPolicy"/> with the amount of the
/// withdrawal's own entries.
/// </remarks>
public static class PostingPolicy
{
    /// <summary>The outcomes that end a transfer or a withdrawal: one of each group per source id, never both.</summary>
    public static IReadOnlyList<ExclusiveOutcome> ExclusiveOutcomes { get; } =
    [
        new("transfer", [EntryKind.TransferCompleted, EntryKind.TransferReleased]),
        new("withdrawal", [EntryKind.WithdrawalCompleted, EntryKind.WithdrawalReleased]),
    ];

    /// <summary>The kinds that end the same transfer or withdrawal the other way than <paramref name="kind"/> (none for most kinds).</summary>
    public static IReadOnlyList<EntryKind> ConflictsWith(EntryKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return
        [
            .. ExclusiveOutcomes
                .Where(group => group.Kinds.Contains(kind))
                .SelectMany(group => group.Kinds)
                .Where(other => other != kind),
        ];
    }

    /// <summary>
    /// Whether <paramref name="draft"/> may be posted, given the entries already posted (any source; only those about
    /// the draft's source count). Its business key posted already: a duplicate. An excluding outcome posted: a
    /// contradiction of a finished fact. Neither is an error: the event is recorded and nothing is posted.
    /// </summary>
    public static PostingDecision Decide(PostingDraft draft, IEnumerable<JournalEntry> posted)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(posted);

        var kinds = posted.Where(entry => entry.SourceId == draft.SourceId).Select(entry => entry.Kind).ToHashSet();
        if (kinds.Contains(draft.Kind))
        {
            return new PostingDecision(PostingVerdict.AlreadyPosted);
        }

        var finishedAs = ConflictsWith(draft.Kind).FirstOrDefault(kinds.Contains);
        return finishedAs is null
            ? new PostingDecision(PostingVerdict.Post)
            : new PostingDecision(PostingVerdict.Contradicted, finishedAs);
    }

    /// <summary>Top-up: the card gateway owes us, we owe the customer. Dr card-clearing / Cr customer-wallets.</summary>
    public static PostingDraft TopUp(Guid topUpId, Guid walletId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.TopUp, topUpId, amount.Currency,
            $"Top-up {topUpId} to wallet {walletId}",
            [LineDraft.Debit(CardClearing, amount.Amount), LineDraft.Credit(CustomerWallets, amount.Amount, walletId)]);
    }

    /// <summary>Transfer accepted: the sender's money goes on hold. Dr customer-wallets / Cr customer-holds (sender).</summary>
    public static PostingDraft TransferHold(Guid transferId, Guid senderWalletId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.TransferHold, transferId, amount.Currency,
            $"Transfer {transferId}: hold on wallet {senderWalletId}",
            [LineDraft.Debit(CustomerWallets, amount.Amount, senderWalletId), LineDraft.Credit(CustomerHolds, amount.Amount, senderWalletId)]);
    }

    /// <summary>Transfer posted: the sender's hold is captured, the recipient credited. Dr customer-holds (sender) /
    /// Cr customer-wallets (recipient). Total owed to customers is unchanged.</summary>
    public static PostingDraft TransferCompleted(Guid transferId, Guid senderWalletId, Guid recipientWalletId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.TransferCompleted, transferId, amount.Currency,
            $"Transfer {transferId}: wallet {senderWalletId} to wallet {recipientWalletId}",
            [LineDraft.Debit(CustomerHolds, amount.Amount, senderWalletId), LineDraft.Credit(CustomerWallets, amount.Amount, recipientWalletId)]);
    }

    /// <summary>Transfer flagged: the hold goes back to the sender. Dr customer-holds / Cr customer-wallets (sender).</summary>
    public static PostingDraft TransferReleased(Guid transferId, Guid senderWalletId, Money amount, string? reasonCode)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.TransferReleased, transferId, amount.Currency,
            $"Transfer {transferId} rejected ({reasonCode}): hold released on wallet {senderWalletId}",
            [LineDraft.Debit(CustomerHolds, amount.Amount, senderWalletId), LineDraft.Credit(CustomerWallets, amount.Amount, senderWalletId)]);
    }

    /// <summary>Withdrawal accepted: the money goes on hold. Dr customer-wallets / Cr customer-holds.</summary>
    public static PostingDraft WithdrawalHold(Guid withdrawalId, Guid walletId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.WithdrawalHold, withdrawalId, amount.Currency,
            $"Withdrawal {withdrawalId}: hold on wallet {walletId}",
            [LineDraft.Debit(CustomerWallets, amount.Amount, walletId), LineDraft.Credit(CustomerHolds, amount.Amount, walletId)]);
    }

    /// <summary>Wallet captured the withdrawal's hold: the money leaves the customer for the payout. Dr customer-holds /
    /// Cr payout-clearing (cleared by the bank leg, <see cref="PayoutSettled"/>).</summary>
    public static PostingDraft WithdrawalCompleted(Guid withdrawalId, Guid walletId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.WithdrawalCompleted, withdrawalId, amount.Currency,
            $"Withdrawal {withdrawalId}: hold captured on wallet {walletId}",
            [LineDraft.Debit(CustomerHolds, amount.Amount, walletId), LineDraft.Credit(PayoutClearing, amount.Amount)]);
    }

    /// <summary>The payout failed: the hold goes back to the customer. Dr customer-holds / Cr customer-wallets.</summary>
    public static PostingDraft WithdrawalReleased(Guid withdrawalId, Guid walletId, Money amount, string? reasonCode)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.WithdrawalReleased, withdrawalId, amount.Currency,
            $"Withdrawal {withdrawalId} failed ({reasonCode}): hold released on wallet {walletId}",
            [LineDraft.Debit(CustomerHolds, amount.Amount, walletId), LineDraft.Credit(CustomerWallets, amount.Amount, walletId)]);
    }

    /// <summary>The bank leg of a confirmed payout: Dr payout-clearing / Cr bank-settlement.</summary>
    public static PostingDraft PayoutSettled(Guid withdrawalId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return new PostingDraft(EntryKind.PayoutSettled, withdrawalId, amount.Currency,
            $"Withdrawal {withdrawalId}: paid out by the bank",
            [LineDraft.Debit(PayoutClearing, amount.Amount), LineDraft.Credit(BankSettlement, amount.Amount)]);
    }
}
