using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Domain.SeedWork;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Domain.UnitTests;

public class JournalEntryTests
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Wallet = Guid.NewGuid();
    private static readonly Currency Bdt = Currency.Create("BDT");

    private static JournalEntry TopUp(Guid? topUpId = null, long amount = 10_000) => JournalEntry.Post(
        EntryKind.TopUp, topUpId ?? Guid.NewGuid(), "wallet.topped-up.v1", Guid.NewGuid(), Bdt, When, When, "top-up",
        [LineDraft.Debit(CardClearing, amount), LineDraft.Credit(CustomerWallets, amount, Wallet)]);

    [Fact]
    public void A_balanced_entry_is_posted_with_numbered_lines_that_repeat_the_entry()
    {
        var entry = TopUp(amount: 25_000);

        Assert.Equal(25_000, entry.Amount);
        Assert.Equal([1, 2], entry.Lines.Select(line => line.LineNumber));
        Assert.All(entry.Lines, line =>
        {
            Assert.Equal(entry.Id, line.EntryId);
            Assert.Equal(Bdt, line.Currency);
            Assert.Equal(When, line.EffectiveAt);
            Assert.Equal(entry.SourceId, line.SourceId);
        });
        Assert.Equal(entry.Lines.Where(l => l.Side == EntrySide.Debit).Sum(l => l.Amount),
            entry.Lines.Where(l => l.Side == EntrySide.Credit).Sum(l => l.Amount));
    }

    [Fact]
    public void An_unbalanced_entry_is_refused()
    {
        var error = Assert.Throws<DomainException>(() => JournalEntry.Post(
            EntryKind.TopUp, Guid.NewGuid(), "wallet.topped-up.v1", null, Bdt, When, When, "x",
            [LineDraft.Debit(CardClearing, 100), LineDraft.Credit(CustomerWallets, 99, Wallet)]));
        Assert.Contains("does not balance", error.Message, StringComparison.Ordinal);
    }

    public static TheoryData<LineDraft[]> InvalidLines => new()
    {
        { [LineDraft.Debit(CardClearing, 100)] },                                                     // one line
        { [LineDraft.Debit(CardClearing, 0), LineDraft.Credit(CustomerWallets, 0, Wallet)] },          // zero
        { [LineDraft.Debit(CardClearing, -5), LineDraft.Credit(CustomerWallets, -5, Wallet)] },        // negative
        { [LineDraft.Debit("petty-cash", 100), LineDraft.Credit(CustomerWallets, 100, Wallet)] },      // unknown account
        { [LineDraft.Debit(CardClearing, 100), LineDraft.Credit(CustomerWallets, 100)] },              // customer line, no wallet
        { [LineDraft.Debit(CardClearing, 100, Wallet), LineDraft.Credit(CustomerWallets, 100, Wallet)] }, // wallet on a GL account
    };

    [Theory]
    [MemberData(nameof(InvalidLines))]
    public void Invalid_lines_are_refused(LineDraft[] lines) =>
        Assert.Throws<DomainException>(() => JournalEntry.Post(
            EntryKind.TopUp, Guid.NewGuid(), "wallet.topped-up.v1", null, Bdt, When, When, "x", lines));

    [Fact]
    public void A_posted_draft_keeps_its_key_currency_and_lines_and_its_total_is_money()
    {
        var topUpId = Guid.NewGuid();
        var draft = PostingPolicy.TopUp(topUpId, Wallet, Money.Create(4_000, "BDT"));

        var entry = JournalEntry.Post(draft, "wallet.topped-up.v1", Guid.NewGuid(), When, When);

        Assert.Equal((EntryKind.TopUp, topUpId, Bdt, draft.Description), (entry.Kind, entry.SourceId, entry.Currency, entry.Description));
        Assert.Equal(Money.Create(4_000, Bdt), entry.Total);
        Assert.Equal(draft.Lines, entry.Lines.Select(line => new LineDraft(line.AccountCode, line.Side, line.Amount, line.WalletId)));
    }

    [Fact]
    public void Unknown_kinds_empty_sources_and_reversals_through_Post_are_refused()
    {
        LineDraft[] lines = [LineDraft.Debit(CardClearing, 1), LineDraft.Credit(CustomerWallets, 1, Wallet)];
        Assert.Throws<DomainException>(() => JournalEntry.Post(EntryKind.Create("fee"), Guid.NewGuid(), "e", null, Bdt, When, When, "x", lines));
        Assert.Throws<DomainException>(() => JournalEntry.Post(EntryKind.TopUp, Guid.Empty, "e", null, Bdt, When, When, "x", lines));
        Assert.Throws<DomainException>(() => JournalEntry.Post(EntryKind.Reversal, Guid.NewGuid(), "e", null, Bdt, When, When, "x", lines));
    }

    [Fact]
    public void The_id_is_stable_per_business_key()
    {
        var topUpId = Guid.NewGuid();

        Assert.Equal(TopUp(topUpId).Id, TopUp(topUpId).Id);
        Assert.Equal(JournalEntry.IdFor(EntryKind.TopUp, topUpId), TopUp(topUpId).Id);
        Assert.NotEqual(JournalEntry.IdFor(EntryKind.TopUp, topUpId), JournalEntry.IdFor(EntryKind.TransferHold, topUpId));
        Assert.Equal(8, JournalEntry.IdFor(EntryKind.TopUp, topUpId).Version);
    }

    [Fact]
    public void A_reversal_swaps_every_side_keeps_the_business_id_and_nets_to_zero()
    {
        var original = TopUp(amount: 7_500);
        var later = When.AddHours(2);

        var reversal = original.Reverse("posted twice by mistake", "operator-1", later);

        Assert.Equal((EntryKind.Reversal, original.Id, original.Id), (reversal.Kind, reversal.SourceId, reversal.ReversesEntryId));
        Assert.Equal(JournalEntry.IdFor(EntryKind.Reversal, original.Id), reversal.Id);
        Assert.Equal((later, "operator-1", 7_500L), (reversal.EffectiveAt, reversal.PostedBy, reversal.Amount));
        Assert.All(reversal.Lines, line => Assert.Equal(original.SourceId, line.SourceId));
        foreach (var account in original.Lines.Select(l => l.AccountCode).Distinct())
        {
            var net = original.Lines.Concat(reversal.Lines).Where(l => l.AccountCode == account).Sum(l => l.CreditMinusDebit);
            Assert.Equal(0, net);
        }
    }

    [Fact]
    public void A_reversal_cannot_be_reversed_and_needs_a_reason()
    {
        var original = TopUp();
        Assert.Throws<DomainException>(() => original.Reverse(" ", "operator-1", When));
        Assert.Throws<DomainException>(() => original.Reverse(new string('x', 201), "operator-1", When));

        var reversal = original.Reverse("wrong", "operator-1", When);
        Assert.Throws<DomainException>(() => reversal.Reverse("again", "operator-1", When));
    }

    [Fact]
    public void Times_are_stored_in_UTC()
    {
        var unspecified = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Unspecified);
        var entry = JournalEntry.Post(EntryKind.TopUp, Guid.NewGuid(), "e", null, Bdt, unspecified, unspecified, "x",
            [LineDraft.Debit(CardClearing, 1), LineDraft.Credit(CustomerWallets, 1, Wallet)]);

        Assert.Equal(DateTimeKind.Utc, entry.EffectiveAt.Kind);
        Assert.Equal(DateTimeKind.Utc, entry.RecordedAt.Kind);
    }
}

public class ChartOfAccountsTests
{
    [Fact]
    public void The_chart_has_unique_codes_and_numbers_and_assets_before_liabilities()
    {
        Assert.Equal(ChartOfAccounts.All.Count, ChartOfAccounts.All.Select(a => a.Code).Distinct().Count());
        Assert.Equal(ChartOfAccounts.All.Count, ChartOfAccounts.All.Select(a => a.Number).Distinct().Count());
        Assert.All(ChartOfAccounts.All.Where(a => a.Type == AccountType.Asset), a => Assert.InRange(a.Number, 1000, 1999));
        Assert.All(ChartOfAccounts.All.Where(a => a.Type == AccountType.Liability), a => Assert.InRange(a.Number, 2000, 2999));
    }

    [Fact]
    public void Balances_are_on_the_normal_side()
    {
        Assert.Equal(70, ChartOfAccounts.Find(CardClearing)!.BalanceOf(debits: 100, credits: 30));
        Assert.Equal(70, ChartOfAccounts.Find(CustomerWallets)!.BalanceOf(debits: 30, credits: 100));
        Assert.Null(ChartOfAccounts.Find("nope"));
    }

    [Fact]
    public void The_functional_currency_is_BDT()
    {
        Assert.Equal(Currency.Create("BDT"), ChartOfAccounts.FunctionalCurrency);
    }
}
