using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

public class WalletAccountTests
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public void A_wallet_opens_empty_and_says_so()
    {
        var walletId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        var wallet = WalletAccount.Open(walletId, customerId, _clock);

        Assert.Equal(Money.Zero, wallet.Balance);
        Assert.Equal(Money.Zero, wallet.AvailableBalance);
        Assert.Equal("BDT", wallet.Currency);
        Assert.Equal(0, wallet.Version);
        Assert.Equal(_clock.Now.UtcDateTime, wallet.OpenedOn);
        var opened = Assert.IsType<WalletOpenedDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.Equal(walletId, opened.WalletId);
        Assert.Equal(customerId, opened.CustomerId);
    }

    [Fact]
    public void A_wallet_needs_an_id_and_a_customer()
    {
        Assert.Throws<DomainException>(() => WalletAccount.Open(Guid.Empty, Guid.NewGuid(), _clock));
        Assert.Throws<DomainException>(() => WalletAccount.Open(Guid.NewGuid(), Guid.Empty, _clock));
    }

    [Fact]
    public void A_wallet_belongs_to_the_owner_kyc_recorded()
    {
        var owned = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, "user-1");
        var unowned = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock);

        Assert.Equal("user-1", owned.OwnerId);
        Assert.True(owned.IsOwnedBy("user-1"));
        Assert.False(owned.IsOwnedBy("USER-1"));
        Assert.False(owned.IsOwnedBy(null));
        Assert.Null(unowned.OwnerId);
        Assert.False(unowned.IsOwnedBy("user-1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_blank_or_too_long_owner_is_refused(string ownerId)
    {
        Assert.Throws<DomainException>(() => WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, ownerId));
        Assert.Throws<DomainException>(() =>
            WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, new string('x', Owner.MaxLength + 1)));
        Assert.Throws<DomainException>(() => Customers.VerifiedCustomer.Record(Guid.NewGuid(), DateTime.UtcNow, ownerId));
    }

    [Fact]
    public void A_top_up_credits_the_wallet_and_books_a_balanced_posting()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        var topUpId = Guid.NewGuid();

        var posting = wallet.TopUp(topUpId, Money.Of(5_000), _clock);

        Assert.Equal(Money.Of(5_000), wallet.Balance);
        Assert.Equal(1, wallet.Version);
        Assert.Equal(topUpId, posting.Id);
        Assert.Equal(PostingKind.TopUp, posting.Kind);
        Assert.Equal(0, posting.Entries.Sum(entry => entry.AmountMinor));
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.Wallet && e.WalletId == wallet.Id && e.AmountMinor == 5_000);
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.CardGateway && e.WalletId is null && e.AmountMinor == -5_000);
        var toppedUp = Assert.IsType<WalletToppedUpDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.Equal(5_000, toppedUp.Balance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_000_001)]
    public void A_top_up_must_be_above_zero_and_within_the_limit(long amount)
    {
        var wallet = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => wallet.TopUp(Guid.NewGuid(), Money.Of(amount), _clock));
        Assert.Equal(Money.Zero, wallet.Balance);
    }

    [Fact]
    public void A_hold_lowers_the_available_balance_but_not_the_balance()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);

        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(400), HoldReason.Transfer, Guid.NewGuid(), _clock);

        Assert.True(hold.IsOpen);
        Assert.Equal(Money.Of(1_000), wallet.Balance);
        Assert.Equal(Money.Of(600), wallet.AvailableBalance);
        Assert.Equal(2, wallet.Version);
        Assert.IsType<HoldPlacedDomainEvent>(Assert.Single(wallet.DomainEvents));
    }

    [Fact]
    public void The_available_balance_never_goes_below_zero()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        wallet.PlaceHold(Guid.NewGuid(), Money.Of(700), HoldReason.Transfer, Guid.NewGuid(), _clock);

        var refused = Assert.Throws<DomainException>(() =>
            wallet.PlaceHold(Guid.NewGuid(), Money.Of(301), HoldReason.Withdrawal, Guid.NewGuid(), _clock));

        Assert.Contains("available balance", refused.Message, StringComparison.Ordinal);
        Assert.Equal(Money.Of(300), wallet.AvailableBalance);
        Assert.Single(wallet.Holds);
    }

    [Fact]
    public void A_zero_hold_is_refused()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);

        Assert.Throws<DomainException>(() =>
            wallet.PlaceHold(Guid.NewGuid(), Money.Zero, HoldReason.Transfer, Guid.NewGuid(), _clock));
    }

    [Fact]
    public void Capturing_a_hold_debits_the_balance()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(400), HoldReason.Withdrawal, Guid.NewGuid(), _clock);

        var captured = wallet.CaptureHold(hold.Id, _clock);

        Assert.Equal(Money.Of(400), captured);
        Assert.Equal(Money.Of(600), wallet.Balance);
        Assert.Equal(Money.Of(600), wallet.AvailableBalance);
        Assert.Equal(HoldStatus.Captured, hold.Status);
        Assert.Equal(_clock.Now.UtcDateTime, hold.ClosedOn);
    }

    [Fact]
    public void Releasing_a_hold_frees_the_money_without_moving_it()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(400), HoldReason.Transfer, Guid.NewGuid(), _clock);

        wallet.ReleaseHold(hold.Id, _clock);

        Assert.Equal(Money.Of(1_000), wallet.Balance);
        Assert.Equal(Money.Of(1_000), wallet.AvailableBalance);
        Assert.Equal(HoldStatus.Released, hold.Status);
    }

    [Fact]
    public void A_closed_or_unknown_hold_cannot_be_closed_again()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(400), HoldReason.Transfer, Guid.NewGuid(), _clock);
        wallet.ReleaseHold(hold.Id, _clock);

        Assert.Throws<DomainException>(() => wallet.CaptureHold(hold.Id, _clock));
        Assert.Throws<DomainException>(() => wallet.ReleaseHold(hold.Id, _clock));
        Assert.Throws<DomainException>(() => wallet.ReleaseHold(Guid.NewGuid(), _clock));
    }

    [Fact]
    public void Every_change_bumps_the_version()
    {
        var wallet = Wallets.WithBalance(0, _clock);

        wallet.Credit(Money.Of(10));
        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(5), HoldReason.Transfer, Guid.NewGuid(), _clock);
        wallet.CaptureHold(hold.Id, _clock);

        Assert.Equal(3, wallet.Version);
    }
}
