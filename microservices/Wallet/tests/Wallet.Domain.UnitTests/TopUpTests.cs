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

        var posting = topUp.Complete(wallet, "fake-card-1", _clock);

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

        topUp.Decline("card-declined", _clock);

        Assert.Equal(TopUpStatus.Declined, topUp.Status);
        Assert.Equal("card-declined", topUp.DeclineReason);
        Assert.Equal(Money.Zero, wallet.Balance);
        var declined = Assert.IsType<TopUpDeclinedDomainEvent>(Assert.Single(topUp.DomainEvents));
        Assert.Equal("card-declined", declined.ReasonCode);
        Assert.Equal(wallet.CustomerId, declined.CustomerId);
    }

    [Fact]
    public void A_finished_top_up_cannot_be_completed_or_declined_again()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);
        topUp.Complete(wallet, "ref", _clock);

        Assert.Throws<DomainException>(() => topUp.Complete(wallet, "ref", _clock));
        Assert.Throws<DomainException>(() => topUp.Decline("card-declined", _clock));
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    [Fact]
    public void Another_wallet_cannot_complete_the_top_up()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var other = Wallets.WithBalance(0, _clock);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _clock);

        Assert.Throws<DomainException>(() => topUp.Complete(other, "ref", _clock));
        Assert.Equal(Money.Zero, other.Balance);
    }

    [Fact]
    public void A_missing_reason_is_unknown()
    {
        var topUp = TopUp.Request(Guid.NewGuid(), Wallets.WithBalance(0, _clock), Money.Of(5_000), _clock);

        topUp.Decline("  ", _clock);

        Assert.Equal(ReasonCode.Unknown, topUp.DeclineReason);
    }
}
