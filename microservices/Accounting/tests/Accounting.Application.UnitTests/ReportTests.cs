using Accounting.Application.UseCases.Reports;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Application.UnitTests;

public class ReportTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_empty_ledger_has_a_balanced_trial_balance_with_every_account_at_zero()
    {
        var trial = LedgerReports.TrialBalance(null, []);

        Assert.True(trial.Balanced);
        Assert.Equal(All.Count, trial.Accounts.Count);
        Assert.All(trial.Accounts, account => Assert.Equal((0L, 0L, 0L), (account.Debits, account.Credits, account.Balance)));
        Assert.All(trial.Accounts, account => Assert.Equal(FunctionalCurrency.Code, account.Currency));
    }

    [Fact]
    public void The_trial_balance_reports_normal_side_balances_and_an_imbalance_per_currency()
    {
        AccountTotals[] totals =
        [
            new(CardClearing, "BDT", 1_000, 0),
            new(CustomerWallets, "BDT", 200, 1_000),
            new(CustomerHolds, "BDT", 0, 200),
        ];

        var trial = LedgerReports.TrialBalance(Now, totals);
        Assert.True(trial.Balanced);
        Assert.Equal(1_000, trial.Accounts.Single(a => a.Code == CardClearing).Balance);
        Assert.Equal(800, trial.Accounts.Single(a => a.Code == CustomerWallets).Balance);
        Assert.Equal(new CurrencyTotalsDto("BDT", 1_200, 1_200, true), Assert.Single(trial.Totals));

        var broken = LedgerReports.TrialBalance(Now, [.. totals, new AccountTotals(BankSettlement, "BDT", 1, 0)]);
        Assert.False(broken.Balanced);
    }

    [Fact]
    public void The_reconciliation_lists_mismatches_clearing_items_and_holds()
    {
        var wallet = Guid.NewGuid();
        var withdrawal = Guid.NewGuid();
        var transfer = Guid.NewGuid();

        var report = LedgerReports.Reconciliation(
            Now,
            [new(CardClearing, "BDT", 500, 0), new(CustomerWallets, "BDT", 0, 500)],
            [new(wallet, Guid.NewGuid(), Now, "BDT", ReportedBalance: 500, LedgerBalance: 400), new(Guid.NewGuid(), Guid.NewGuid(), Now, "BDT", 10, 10)],
            [new(withdrawal, null, "BDT", Net: -300, Now)],
            [new(transfer, wallet, "BDT", Net: 100, Now)],
            [],
            []);

        Assert.False(report.Clean);
        Assert.Equal(2, report.Wallets.WalletsChecked);
        var mismatch = Assert.Single(report.Wallets.Mismatches);
        Assert.Equal((wallet, -100L), (mismatch.WalletId, mismatch.Difference));
        var clearing = Assert.Single(report.PayoutClearing);
        Assert.Equal((withdrawal, 300L, "paid-by-bank-not-captured-by-wallet"), (clearing.WithdrawalId, clearing.Amount, clearing.Status));
        Assert.Equal(100, Assert.Single(report.OpenHolds).Amount);
    }

    [Fact]
    public void Timing_items_alone_keep_the_reconciliation_clean_but_a_contradiction_does_not()
    {
        var clean = LedgerReports.Reconciliation(Now, [], [], [new(Guid.NewGuid(), null, "BDT", 10, Now)],
            [new(Guid.NewGuid(), Guid.NewGuid(), "BDT", 10, Now)], [new(Guid.NewGuid(), Guid.NewGuid(), Now)], []);
        var contradicted = LedgerReports.Reconciliation(Now, [], [], [], [], [], [new(Guid.NewGuid(), "failed", "completed")]);

        Assert.True(clean.Clean);
        Assert.False(contradicted.Clean);
    }
}
