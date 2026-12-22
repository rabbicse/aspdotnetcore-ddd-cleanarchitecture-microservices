using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

public class TopUpTests
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public void Requesting_a_top_up_stores_it_pending_asks_for_the_charge_and_credits_nothing()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUpId = Guid.NewGuid();

        var topUp = TopUp.Request(topUpId, wallet, Money.Of(5_000), _clock);

        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(wallet.Id, topUp.WalletId);
        Assert.Equal(wallet.CustomerId, topUp.CustomerId);
        Assert.False(topUp.IsFinished);
        Assert.Equal(Money.Zero, wallet.Balance);
        var requested = Assert.IsType<TopUpRequestedDomainEvent>(Assert.Single(topUp.DomainEvents));
        Assert.Equal(topUpId, requested.TopUpId);
        Assert.Equal(5_000, requested.Amount);
        Assert.Equal("BDT", requested.Currency);
        Assert.Equal(_clock.Now.UtcDateTime, requested.OccurredOn);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_000_001)]
    public void A_top_up_of_nothing_or_above_the_maximum_is_refused(long amount)
    {
        var wallet = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => TopUp.Request(Guid.NewGuid(), wallet, Money.Of(amount), _clock));
        Assert.Throws<DomainException>(() => TopUp.Request(Guid.Empty, wallet, Money.Of(1), _clock));
    }

    [Fact]
    public void Completing_credits_the_wallet_and_returns_a_balanced_top_up_posting()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        _clock.Now = _clock.Now.AddSeconds(3);

        var settlement = topUp.Complete(wallet, Money.Of(5_000), "fake-card-1", _clock);
        var posting = settlement.Posting!;

        Assert.Equal(TransitionOutcome.Applied, settlement.Outcome);
        Assert.Equal(TopUpStatus.Completed, topUp.Status);
        Assert.Equal("fake-card-1", topUp.CardReference);
        Assert.Equal(_clock.Now.UtcDateTime, topUp.UpdatedOn);
        Assert.Equal(Money.Of(6_000), wallet.Balance);
        Assert.Equal(topUp.Id, posting.Id);
        Assert.Equal(PostingKind.TopUp, posting.Kind);
        Assert.Equal(0, posting.Entries.Sum(entry => entry.AmountMinor));
        var credited = Assert.IsType<WalletToppedUpDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.Equal(topUp.Id, credited.TopUpId);
        Assert.Equal(6_000, credited.Balance);
    }

    [Fact]
    public void Declining_credits_nothing_and_keeps_the_reason()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.ClearDomainEvents();

        var outcome = topUp.Decline("card-declined", _clock);

        Assert.Equal(TransitionOutcome.Applied, outcome);
        Assert.Equal(TopUpStatus.Declined, topUp.Status);
        Assert.Equal("card-declined", topUp.DeclineReason);
        Assert.Equal(Money.Zero, wallet.Balance);
        var declined = Assert.IsType<TopUpDeclinedDomainEvent>(Assert.Single(topUp.DomainEvents));
        Assert.Equal("card-declined", declined.ReasonCode);
        Assert.Equal(wallet.CustomerId, declined.CustomerId);
    }

    [Fact]
    public void A_completed_top_up_absorbs_the_same_answer_and_a_contradicting_one()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.Complete(wallet, Money.Of(5_000), "ref", _clock);
        wallet.ClearDomainEvents();
        topUp.ClearDomainEvents();
        var version = topUp.Version;

        var again = topUp.Complete(wallet, Money.Of(5_000), "ref", _clock);
        var declined = topUp.Decline("card-declined", _clock);

        Assert.Same(Settlement.AlreadyDone, again);
        Assert.Null(again.Posting);
        Assert.Equal(TransitionOutcome.Contradicted, declined);
        Assert.Equal(TopUpStatus.Completed, topUp.Status);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
        Assert.Empty(wallet.DomainEvents);
        Assert.Empty(topUp.DomainEvents);
        Assert.Equal(version, topUp.Version);
    }

    [Fact]
    public void A_declined_top_up_absorbs_the_same_answer_and_a_contradicting_one()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.Decline("card-declined", _clock);
        topUp.ClearDomainEvents();

        Assert.Equal(TransitionOutcome.AlreadyDone, topUp.Decline("card-declined", _clock));
        Assert.Same(Settlement.Contradicted, topUp.Complete(wallet, Money.Of(5_000), "ref", _clock));
        Assert.Equal(TopUpStatus.Declined, topUp.Status);
        Assert.Equal(Money.Zero, wallet.Balance);
        Assert.Empty(topUp.DomainEvents);
    }

    [Fact]
    public void Another_wallet_cannot_complete_the_top_up()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var other = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);

        Assert.Throws<DomainException>(() => topUp.Complete(other, Money.Of(5_000), "ref", _clock));
        Assert.Equal(Money.Zero, other.Balance);
    }

    [Theory]
    [InlineData(4_999, "BDT")]
    [InlineData(5_001, "BDT")]
    public void An_approval_for_another_amount_credits_nothing(long approved, string currency)
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);

        Assert.Throws<DomainException>(() => topUp.Complete(wallet, Money.Of(approved, currency), "ref", _clock));
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(Money.Zero, wallet.Balance);
    }

    [Fact]
    public void A_wallet_that_is_not_active_cannot_be_topped_up_but_a_pending_top_up_still_credits_it()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var pending = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        wallet.Suspend(WalletAccount.KycPendingReason, _clock);

        Assert.Throws<DomainException>(() => TopUp.Request(Guid.NewGuid(), wallet, Money.Of(1), _clock));

        var settlement = pending.Complete(wallet, Money.Of(5_000), "ref", _clock);

        Assert.NotNull(settlement.Posting);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    // ---- asking for the charge again -------------------------------------------------------------

    [Fact]
    public void The_charge_is_asked_for_again_once_due_with_the_same_amount()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.ClearDomainEvents();
        var resendAfter = TimeSpan.FromMinutes(5);

        Assert.Equal(ChargeResendOutcome.NotDue, topUp.RequestChargeAgain(resendAfter, 3, _clock));
        Assert.Empty(topUp.DomainEvents);

        _clock.Now = _clock.Now.Add(resendAfter);
        var outcome = topUp.RequestChargeAgain(resendAfter, 3, _clock);

        Assert.Equal(ChargeResendOutcome.Sent, outcome);
        Assert.Equal(1, topUp.ChargeResends);
        Assert.Equal(_clock.Now.UtcDateTime, topUp.ChargeResentOn);
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(1, topUp.Version);
        var again = Assert.IsType<TopUpChargeRequestedAgainDomainEvent>(Assert.Single(topUp.DomainEvents));
        Assert.Equal(topUp.Id, again.TopUpId);
        Assert.Equal(5_000, again.Amount);
        Assert.Equal("BDT", again.Currency);
        Assert.Equal(1, again.Resends);

        // The next ask counts from this one.
        Assert.Equal(ChargeResendOutcome.NotDue, topUp.RequestChargeAgain(resendAfter, 3, _clock));
        Assert.False(topUp.IsChargeRequestDue(_clock.Now.UtcDateTime.AddSeconds(-1)));
        Assert.True(topUp.IsChargeRequestDue(_clock.Now.UtcDateTime));
    }

    [Fact]
    public void The_charge_is_asked_for_again_a_bounded_number_of_times_and_the_top_up_stays_pending()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        var resendAfter = TimeSpan.FromMinutes(5);

        for (var i = 0; i < 2; i++)
        {
            _clock.Now = _clock.Now.Add(resendAfter);
            Assert.Equal(ChargeResendOutcome.Sent, topUp.RequestChargeAgain(resendAfter, 2, _clock));
        }

        topUp.ClearDomainEvents();
        _clock.Now = _clock.Now.Add(resendAfter);

        Assert.Equal(ChargeResendOutcome.LimitReached, topUp.RequestChargeAgain(resendAfter, 2, _clock));
        Assert.Equal(2, topUp.ChargeResends);
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Empty(topUp.DomainEvents);
    }

    [Fact]
    public void A_finished_top_up_is_never_asked_for_again()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.Decline("card-declined", _clock);
        topUp.ClearDomainEvents();
        _clock.Now = _clock.Now.AddHours(1);

        Assert.Equal(ChargeResendOutcome.Finished, topUp.RequestChargeAgain(TimeSpan.FromMinutes(5), 3, _clock));
        Assert.False(topUp.IsChargeRequestDue(_clock.Now.UtcDateTime));
        Assert.Empty(topUp.DomainEvents);
    }

    [Fact]
    public void Asking_again_needs_a_positive_delay_and_a_non_negative_limit()
    {
        var topUp = TopUp.Request(Guid.NewGuid(), Wallets.WithBalance(0, _clock), Money.Of(5_000), _clock);

        Assert.Throws<ArgumentOutOfRangeException>(() => topUp.RequestChargeAgain(TimeSpan.Zero, 3, _clock));
        Assert.Throws<ArgumentOutOfRangeException>(() => topUp.RequestChargeAgain(TimeSpan.FromMinutes(5), -1, _clock));
    }

    [Fact]
    public void A_missing_reason_is_unknown()
    {
        var topUp = TopUp.Request(Guid.NewGuid(), Wallets.WithBalance(0, _clock), Money.Of(5_000), _clock);

        topUp.Decline("  ", _clock);

        Assert.Equal(ReasonCode.Unknown, topUp.DeclineReason);
    }
}
