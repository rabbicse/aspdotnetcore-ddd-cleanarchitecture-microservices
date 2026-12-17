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
        Assert.Throws<DomainException>(() => WalletBalanceReport.Record(Guid.NewGuid(), Guid.Empty, 0, "BDT", When));
        Assert.Throws<DomainException>(() => WalletBalanceReport.Record(Guid.NewGuid(), Guid.NewGuid(), -1, "BDT", When));
    }
}
