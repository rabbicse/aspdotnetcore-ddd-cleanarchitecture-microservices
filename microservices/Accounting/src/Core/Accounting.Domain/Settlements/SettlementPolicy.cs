using Accounting.Domain.Journal;

namespace Accounting.Domain.Settlements;

/// <summary>Where the bank leg of a withdrawal stands (<see cref="SettlementPolicy.Decide"/>).</summary>
public enum SettlementStatus
{
    /// <summary>Payout has not confirmed the payout (no outcome yet, or it failed): nothing to settle.</summary>
    Unconfirmed,

    /// <summary>The bank leg is posted already.</summary>
    AlreadySettled,

    /// <summary>Confirmed, but no withdrawal entry carries the amount yet: the bank leg waits (the reconciliation lists it).</summary>
    AwaitingAmount,

    /// <summary>Confirmed and the amount is known: post <see cref="SettlementDecision.BankLeg"/>.</summary>
    Due,
}

/// <summary>The bank leg to post: its draft, and the confirmation it is posted from (its event id and business time).</summary>
public sealed record BankLeg(PostingDraft Draft, Guid ConfirmationEventId, DateTime ConfirmedAt);

/// <param name="BankLeg">Set only when <paramref name="Status"/> is <see cref="SettlementStatus.Due"/>.</param>
public sealed record SettlementDecision(SettlementStatus Status, BankLeg? BankLeg = null);

/// <summary>
/// When a withdrawal is settled with the bank. Payout's events carry no amount, so the bank leg (Dr payout-clearing /
/// Cr bank-settlement, <see cref="PostingPolicy.PayoutSettled"/>) is posted once both are known, whichever comes last:
/// Payout's successful outcome, and one of Wallet's withdrawal entries (hold, capture or release) with the amount.
/// It is posted at most once, effective when the bank confirmed it.
/// </summary>
public static class SettlementPolicy
{
    /// <param name="withdrawalId">The withdrawal to settle.</param>
    /// <param name="outcome">Payout's recorded outcome for it, or <see langword="null"/> if there is none yet.</param>
    /// <param name="entries">The entries known about it: those posted in this unit of work first, then the saved ones.
    /// Entries about other sources are ignored.</param>
    public static SettlementDecision Decide(Guid withdrawalId, PayoutOutcome? outcome, IEnumerable<JournalEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (outcome is not { Succeeded: true })
        {
            return new SettlementDecision(SettlementStatus.Unconfirmed);
        }

        var ofWithdrawal = entries.Where(entry => entry.SourceId == withdrawalId).ToList();
        if (ofWithdrawal.Any(entry => entry.Kind == EntryKind.PayoutSettled))
        {
            return new SettlementDecision(SettlementStatus.AlreadySettled);
        }

        var source = ofWithdrawal.FirstOrDefault(entry => EntryKind.WithdrawalKinds.Contains(entry.Kind));
        if (source is null)
        {
            return new SettlementDecision(SettlementStatus.AwaitingAmount);
        }

        return new SettlementDecision(SettlementStatus.Due,
            new BankLeg(PostingPolicy.PayoutSettled(withdrawalId, source.Total), outcome.EventId, outcome.OccurredAt));
    }
}
