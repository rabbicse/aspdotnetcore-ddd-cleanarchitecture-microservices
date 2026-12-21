using Accounting.Domain.Monetary;
using Accounting.Domain.SeedWork;
using Accounting.Domain.Settlements;

namespace Accounting.Domain.UnitTests;

public class SettlementTests
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_payout_outcome_keeps_the_reason_only_when_it_failed()
    {
        var succeeded = PayoutOutcome.Record(Guid.NewGuid(), Guid.NewGuid(), true, "ignored", Guid.NewGuid(), When, When);
        var failed = PayoutOutcome.Record(Guid.NewGuid(), Guid.NewGuid(), false, "bank-declined", Guid.NewGuid(), When, When);

        Assert.Null(succeeded.ReasonCode);
        Assert.Equal("bank-declined", failed.ReasonCode);
        Assert.Equal(failed.Id, failed.WithdrawalId);
    }

    [Fact]
    public void Settlement_records_refuse_missing_ids_and_negative_balances()
    {
        Assert.Throws<DomainException>(() => PayoutOutcome.Record(Guid.Empty, Guid.NewGuid(), true, null, Guid.NewGuid(), When, When));
        Assert.Throws<DomainException>(() => WalletBalanceReport.Record(Guid.NewGuid(), Guid.Empty, Money.Create(0, "BDT"), When));
        Assert.Throws<DomainException>(() => WalletBalanceReport.Record(Guid.NewGuid(), Guid.NewGuid(), Money.Create(-1, "BDT"), When));
        Assert.Throws<DomainException>(() => WalletBalanceReport.Record(Guid.NewGuid(), Guid.NewGuid(), Money.Create(1, "bdt"), When));
    }

    [Fact]
    public void A_balance_report_keeps_the_reported_money()
    {
        var report = WalletBalanceReport.Record(Guid.NewGuid(), Guid.NewGuid(), Money.Create(8_000, "BDT"), When);

        Assert.Equal((8_000L, Currency.Create("BDT")), (report.Balance, report.Currency));
        Assert.Equal(Money.Create(8_000, "BDT"), report.ReportedBalance);
    }

    [Fact]
    public void A_later_result_contradicts_the_recorded_outcome_only_when_it_says_the_opposite()
    {
        var failed = PayoutOutcome.Record(Guid.NewGuid(), Guid.NewGuid(), false, "bank-declined", Guid.NewGuid(), When, When);

        Assert.True(failed.Contradicts(succeeded: true));
        Assert.False(failed.Contradicts(succeeded: false));
    }
}
