using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Domain.UnitTests;

/// <summary>The posting policy: the lines of every kind, and which outcomes exclude each other.</summary>
public class PostingPolicyTests
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();
    private static readonly Money Amount = Money.Create(1_000, "BDT");

    private static (string Account, EntrySide Side, long Amount, Guid? Wallet)[] Lines(PostingDraft draft) =>
        [.. draft.Lines.Select(line => (line.AccountCode, line.Side, line.Amount, line.WalletId))];

    private static JournalEntry Posted(PostingDraft draft) => JournalEntry.Post(draft, "test", Guid.NewGuid(), When, When);

    [Fact]
    public void A_top_up_debits_card_clearing_and_credits_the_wallet()
    {
        var topUpId = Guid.NewGuid();
        var draft = PostingPolicy.TopUp(topUpId, Alice, Amount);

        Assert.Equal((EntryKind.TopUp, topUpId, Currency.Create("BDT")), (draft.Kind, draft.SourceId, draft.Currency));
        Assert.Equal([(CardClearing, EntrySide.Debit, 1_000L, (Guid?)null), (CustomerWallets, EntrySide.Credit, 1_000L, Alice)], Lines(draft));
    }

    [Fact]
    public void A_transfer_holds_then_moves_or_releases_the_senders_money()
    {
        var transferId = Guid.NewGuid();

        Assert.Equal([(CustomerWallets, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerHolds, EntrySide.Credit, 1_000L, Alice)],
            Lines(PostingPolicy.TransferHold(transferId, Alice, Amount)));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 1_000L, Bob)],
            Lines(PostingPolicy.TransferCompleted(transferId, Alice, Bob, Amount)));
        var released = PostingPolicy.TransferReleased(transferId, Alice, Amount, "amount-over-limit");
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 1_000L, Alice)], Lines(released));
        Assert.Contains("amount-over-limit", released.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_withdrawal_holds_then_captures_to_payout_clearing_or_releases_and_the_bank_leg_clears_it()
    {
        var withdrawalId = Guid.NewGuid();

        Assert.Equal([(CustomerWallets, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerHolds, EntrySide.Credit, 1_000L, Alice)],
            Lines(PostingPolicy.WithdrawalHold(withdrawalId, Alice, Amount)));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (PayoutClearing, EntrySide.Credit, 1_000L, null)],
            Lines(PostingPolicy.WithdrawalCompleted(withdrawalId, Alice, Amount)));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 1_000L, Alice)],
            Lines(PostingPolicy.WithdrawalReleased(withdrawalId, Alice, Amount, "bank-declined")));
        Assert.Equal([(PayoutClearing, EntrySide.Debit, 1_000L, (Guid?)null), (BankSettlement, EntrySide.Credit, 1_000L, null)],
            Lines(PostingPolicy.PayoutSettled(withdrawalId, Amount)));
    }

    [Fact]
    public void Every_draft_posts_as_a_balanced_entry()
    {
        var id = Guid.NewGuid();
        PostingDraft[] drafts =
        [
            PostingPolicy.TopUp(id, Alice, Amount), PostingPolicy.TransferHold(id, Alice, Amount),
            PostingPolicy.TransferCompleted(id, Alice, Bob, Amount), PostingPolicy.TransferReleased(id, Alice, Amount, null),
            PostingPolicy.WithdrawalHold(id, Alice, Amount), PostingPolicy.WithdrawalCompleted(id, Alice, Amount),
            PostingPolicy.WithdrawalReleased(id, Alice, Amount, null), PostingPolicy.PayoutSettled(id, Amount),
        ];

        Assert.All(drafts, draft => Assert.Equal(Amount, Posted(draft).Total));
    }

    [Fact]
    public void Completing_and_releasing_one_transfer_or_withdrawal_exclude_each_other()
    {
        Assert.Equal([EntryKind.TransferReleased], PostingPolicy.ConflictsWith(EntryKind.TransferCompleted));
        Assert.Equal([EntryKind.TransferCompleted], PostingPolicy.ConflictsWith(EntryKind.TransferReleased));
        Assert.Equal([EntryKind.WithdrawalReleased], PostingPolicy.ConflictsWith(EntryKind.WithdrawalCompleted));
        Assert.Equal([EntryKind.WithdrawalCompleted], PostingPolicy.ConflictsWith(EntryKind.WithdrawalReleased));
        Assert.All(new[] { EntryKind.TopUp, EntryKind.TransferHold, EntryKind.WithdrawalHold, EntryKind.PayoutSettled, EntryKind.Reversal },
            kind => Assert.Empty(PostingPolicy.ConflictsWith(kind)));
    }

    [Fact]
    public void A_draft_is_posted_once_and_never_against_the_other_outcome()
    {
        var transferId = Guid.NewGuid();
        var hold = PostingPolicy.TransferHold(transferId, Alice, Amount);
        var completed = PostingPolicy.TransferCompleted(transferId, Alice, Bob, Amount);
        var released = PostingPolicy.TransferReleased(transferId, Alice, Amount, "sender-flagged");

        Assert.Equal(new PostingDecision(PostingVerdict.Post), PostingPolicy.Decide(completed, []));
        Assert.Equal(new PostingDecision(PostingVerdict.Post), PostingPolicy.Decide(completed, [Posted(hold)]));
        Assert.Equal(new PostingDecision(PostingVerdict.AlreadyPosted), PostingPolicy.Decide(completed, [Posted(hold), Posted(completed)]));
        Assert.Equal(new PostingDecision(PostingVerdict.Contradicted, EntryKind.TransferCompleted),
            PostingPolicy.Decide(released, [Posted(hold), Posted(completed)]));
    }

    [Fact]
    public void Only_entries_about_the_drafts_source_count()
    {
        var other = PostingPolicy.TransferCompleted(Guid.NewGuid(), Alice, Bob, Amount);

        Assert.Equal(PostingVerdict.Post,
            PostingPolicy.Decide(PostingPolicy.TransferReleased(Guid.NewGuid(), Alice, Amount, null), [Posted(other)]).Verdict);
    }
}
