using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Domain.Settlements;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Domain.UnitTests;

/// <summary>When a withdrawal's bank leg is posted: a successful payout outcome and a withdrawal entry with the amount.</summary>
public class SettlementPolicyTests
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Wallet = Guid.NewGuid();
    private static readonly Money Amount = Money.Create(2_500, "BDT");

    private static JournalEntry Posted(PostingDraft draft) => JournalEntry.Post(draft, "test", Guid.NewGuid(), When, When);

    private static PayoutOutcome Outcome(Guid withdrawalId, bool succeeded) =>
        PayoutOutcome.Record(withdrawalId, Guid.NewGuid(), succeeded, succeeded ? null : "bank-declined", Guid.NewGuid(), When.AddMinutes(5), When);

    [Fact]
    public void Without_a_successful_outcome_nothing_is_settled()
    {
        var withdrawalId = Guid.NewGuid();
        JournalEntry[] hold = [Posted(PostingPolicy.WithdrawalHold(withdrawalId, Wallet, Amount))];

        Assert.Equal(SettlementStatus.Unconfirmed, SettlementPolicy.Decide(withdrawalId, null, hold).Status);
        Assert.Equal(SettlementStatus.Unconfirmed, SettlementPolicy.Decide(withdrawalId, Outcome(withdrawalId, false), hold).Status);
    }

    [Fact]
    public void A_confirmed_payout_waits_for_its_amount()
    {
        var withdrawalId = Guid.NewGuid();
        var otherWithdrawal = Posted(PostingPolicy.WithdrawalHold(Guid.NewGuid(), Wallet, Amount));

        var decision = SettlementPolicy.Decide(withdrawalId, Outcome(withdrawalId, true), [otherWithdrawal]);

        Assert.Equal(new SettlementDecision(SettlementStatus.AwaitingAmount), decision);
    }

    [Fact]
    public void A_confirmed_payout_with_a_known_amount_is_settled_from_the_confirmation()
    {
        var withdrawalId = Guid.NewGuid();
        var outcome = Outcome(withdrawalId, true);

        var decision = SettlementPolicy.Decide(withdrawalId, outcome,
            [Posted(PostingPolicy.WithdrawalCompleted(withdrawalId, Wallet, Amount))]);

        Assert.Equal(SettlementStatus.Due, decision.Status);
        var bankLeg = Assert.IsType<BankLeg>(decision.BankLeg);
        Assert.Equal((EntryKind.PayoutSettled, withdrawalId, outcome.EventId, outcome.OccurredAt),
            (bankLeg.Draft.Kind, bankLeg.Draft.SourceId, bankLeg.ConfirmationEventId, bankLeg.ConfirmedAt));
        Assert.Equal([(PayoutClearing, 2_500L), (BankSettlement, 2_500L)], bankLeg.Draft.Lines.Select(line => (line.AccountCode, line.Amount)));
    }

    [Fact]
    public void A_settled_withdrawal_is_not_settled_again()
    {
        var withdrawalId = Guid.NewGuid();
        JournalEntry[] entries =
        [
            Posted(PostingPolicy.WithdrawalHold(withdrawalId, Wallet, Amount)),
            Posted(PostingPolicy.PayoutSettled(withdrawalId, Amount)),
        ];

        Assert.Equal(new SettlementDecision(SettlementStatus.AlreadySettled), SettlementPolicy.Decide(withdrawalId, Outcome(withdrawalId, true), entries));
    }
}
