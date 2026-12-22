using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Domain.UnitTests;

public class WithdrawalTests
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public void Requesting_a_withdrawal_holds_the_money_and_asks_for_a_payout()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var withdrawalId = Guid.NewGuid();

        var withdrawal = Withdrawal.Request(withdrawalId, wallet, Money.Of(4_000), " bank-ref-1 ", _clock);

        Assert.Equal(WithdrawalStatus.PayoutPending, withdrawal.Status);
        Assert.Equal("bank-ref-1", withdrawal.BankAccountRef);
        Assert.Equal(wallet.CustomerId, withdrawal.CustomerId);
        Assert.Equal(Money.Of(6_000), wallet.AvailableBalance);
        var hold = Assert.Single(wallet.Holds);
        Assert.Equal(HoldReason.Withdrawal, hold.Reason);
        Assert.Equal(withdrawalId, hold.ReasonId);
        var requested = Assert.IsType<WithdrawalRequestedDomainEvent>(Assert.Single(withdrawal.DomainEvents));
        Assert.Equal("bank-ref-1", requested.BankAccountRef);
        Assert.Equal(4_000, requested.Amount);
    }

    [Theory]
    [InlineData(10_001, "ref")]
    [InlineData(0, "ref")]
    [InlineData(100, "")]
    public void An_invalid_withdrawal_is_refused_and_holds_nothing(long amount, string bankAccountRef)
    {
        var wallet = Wallets.WithBalance(10_000, _clock);

        Assert.Throws<DomainException>(() =>
            Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(amount), bankAccountRef, _clock));

        Assert.Empty(wallet.Holds);
    }

    [Fact]
    public void A_too_long_bank_account_reference_is_refused()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);

        Assert.Throws<DomainException>(() => Withdrawal.Request(
            Guid.NewGuid(), wallet, Money.Of(1), new string('x', Withdrawal.MaxBankAccountRefLength + 1), _clock));
    }

    [Fact]
    public void Completing_captures_the_hold_and_books_wallet_minus_bank_plus()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _clock);

        var posting = withdrawal.Complete(wallet, _clock).Posting!;

        Assert.Equal(WithdrawalStatus.Completed, withdrawal.Status);
        Assert.Equal(Money.Of(6_000), wallet.Balance);
        Assert.Equal(Money.Of(6_000), wallet.AvailableBalance);
        Assert.Equal(PostingKind.Withdrawal, posting.Kind);
        Assert.Equal(0, posting.Entries.Sum(entry => entry.AmountMinor));
        Assert.Contains(withdrawal.DomainEvents, e => e is WithdrawalCompletedDomainEvent);
    }

    [Fact]
    public void Failing_releases_the_hold_and_keeps_the_reason()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _clock);

        var outcome = withdrawal.Fail(wallet, "attempts-exhausted", _clock);

        Assert.Equal(TransitionOutcome.Applied, outcome);
        Assert.Equal(WithdrawalStatus.Failed, withdrawal.Status);
        Assert.Equal("attempts-exhausted", withdrawal.FailureReason);
        Assert.Equal(Money.Of(10_000), wallet.Balance);
        Assert.Equal(Money.Of(10_000), wallet.AvailableBalance);
        var failed = Assert.IsType<WithdrawalFailedDomainEvent>(withdrawal.DomainEvents.Last());
        Assert.Equal("attempts-exhausted", failed.ReasonCode);
    }

    [Fact]
    public void A_finished_withdrawal_absorbs_later_results_and_only_its_wallet_counts()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _clock);

        Assert.Throws<DomainException>(() => withdrawal.Complete(Wallets.WithBalance(0, _clock), _clock));

        withdrawal.Fail(wallet, "bank-declined", _clock);
        withdrawal.ClearDomainEvents();
        var version = withdrawal.Version;

        Assert.Same(Settlement.Contradicted, withdrawal.Complete(wallet, _clock));
        Assert.Equal(TransitionOutcome.AlreadyDone, withdrawal.Fail(wallet, "bank-declined", _clock));
        Assert.Equal(WithdrawalStatus.Failed, withdrawal.Status);
        Assert.Equal(Money.Of(10_000), wallet.AvailableBalance);
        Assert.Empty(withdrawal.DomainEvents);
        Assert.Equal(version, withdrawal.Version);
    }

    [Fact]
    public void A_completed_withdrawal_absorbs_the_same_result_and_a_failure()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _clock);
        withdrawal.Complete(wallet, _clock);

        Assert.Same(Settlement.AlreadyDone, withdrawal.Complete(wallet, _clock));
        Assert.Equal(TransitionOutcome.Contradicted, withdrawal.Fail(wallet, "bank-declined", _clock));
        Assert.Equal(Money.Of(6_000), wallet.Balance);
    }

    [Fact]
    public void A_wallet_that_is_not_active_cannot_withdraw_but_a_pending_withdrawal_still_settles()
    {
        var wallet = Wallets.WithBalance(10_000, _clock);
        var pending = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _clock);
        wallet.Close(_clock);

        Assert.Throws<DomainException>(() =>
            Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(1_000), "ref", _clock));

        Assert.NotNull(pending.Complete(wallet, _clock).Posting);
        Assert.Equal(Money.Of(6_000), wallet.Balance);
        Assert.Equal(Money.Of(6_000), wallet.AvailableBalance);
    }
}
