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

        wallet.TopUp(Guid.NewGuid(), Money.Of(10), _clock);
        var hold = wallet.PlaceHold(Guid.NewGuid(), Money.Of(5), HoldReason.Transfer, Guid.NewGuid(), _clock);
        wallet.CaptureHold(hold.Id, _clock);
        wallet.Suspend(WalletAccount.KycPendingReason, _clock);
        wallet.Reactivate(_clock);
        wallet.Close(_clock);

        Assert.Equal(6, wallet.Version);
    }

    [Fact]
    public void Receiving_a_transfer_credits_the_wallet_and_says_so()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var transferId = Guid.NewGuid();

        wallet.ReceiveTransfer(transferId, Money.Of(250), _clock);

        Assert.Equal(Money.Of(1_250), wallet.Balance);
        Assert.Equal(2, wallet.Version);
        var received = Assert.IsType<TransferReceivedDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.Equal(transferId, received.TransferId);
        Assert.Equal(250, received.Amount);
        Assert.Equal(1_250, received.Balance);
    }

    [Fact]
    public void Receiving_nothing_is_refused()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);

        Assert.Throws<DomainException>(() => wallet.ReceiveTransfer(Guid.NewGuid(), Money.Zero, _clock));
        Assert.Equal(Money.Of(1_000), wallet.Balance);
        Assert.Empty(wallet.DomainEvents);
    }

    // ---- lifecycle -------------------------------------------------------------------------------

    [Fact]
    public void A_wallet_opens_active()
    {
        var wallet = Wallets.WithBalance(0, _clock);

        Assert.Equal(WalletStatus.Active, wallet.Status);
        Assert.True(wallet.IsActive);
        Assert.Null(wallet.StatusReason);
        Assert.Null(wallet.StatusChangedOn);
    }

    [Fact]
    public void Suspending_refuses_new_money_movements_and_says_why()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        _clock.Now = _clock.Now.AddMinutes(1);

        var outcome = wallet.Suspend(WalletAccount.KycPendingReason, _clock);

        Assert.Equal(TransitionOutcome.Applied, outcome);
        Assert.Equal(WalletStatus.Suspended, wallet.Status);
        Assert.False(wallet.IsActive);
        Assert.Equal("kyc-pending", wallet.StatusReason);
        Assert.Equal(_clock.Now.UtcDateTime, wallet.StatusChangedOn);
        var suspended = Assert.IsType<WalletSuspendedDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.Equal("kyc-pending", suspended.ReasonCode);
        Assert.Equal(wallet.CustomerId, suspended.CustomerId);
        Assert.Throws<DomainException>(() =>
            wallet.PlaceHold(Guid.NewGuid(), Money.Of(100), HoldReason.Withdrawal, Guid.NewGuid(), _clock));
        Assert.Empty(wallet.Holds);
    }

    [Fact]
    public void A_lifecycle_fact_older_than_the_one_the_wallet_follows_changes_nothing()
    {
        var verifiedOn = _clock.Now.UtcDateTime;
        var wallet = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, verifiedOn: verifiedOn);
        wallet.ClearDomainEvents();

        // A kyc.customer-updated.v1 from before the verification, replayed late from the dead-letter topic.
        var replayed = wallet.Suspend(WalletAccount.KycPendingReason, _clock, verifiedOn.AddMinutes(-5));

        Assert.Equal(TransitionOutcome.Outdated, replayed);
        Assert.Equal(WalletStatus.Active, wallet.Status);
        Assert.Equal(verifiedOn, wallet.StatusAsOf);
        Assert.Equal(0, wallet.Version);
        Assert.Empty(wallet.DomainEvents);

        // The newer update suspends; a stale verification replayed after it does not reactivate.
        Assert.Equal(TransitionOutcome.Applied, wallet.Suspend(WalletAccount.KycPendingReason, _clock, verifiedOn.AddMinutes(10)));
        Assert.Equal(TransitionOutcome.Outdated, wallet.Reactivate(_clock, verifiedOn));
        Assert.Equal(WalletStatus.Suspended, wallet.Status);
        Assert.Equal(verifiedOn.AddMinutes(10), wallet.StatusAsOf);
    }

    [Fact]
    public void A_repeat_confirmed_by_a_newer_fact_remembers_its_time_without_an_event()
    {
        var verifiedOn = _clock.Now.UtcDateTime;
        var wallet = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, verifiedOn: verifiedOn);
        wallet.ClearDomainEvents();

        // Verified again later (a re-verification after an update that was dead-lettered): still active.
        var again = wallet.Reactivate(_clock, verifiedOn.AddHours(1));

        Assert.Equal(TransitionOutcome.AlreadyDone, again);
        Assert.Equal(verifiedOn.AddHours(1), wallet.StatusAsOf);
        Assert.Equal(1, wallet.Version);
        Assert.Empty(wallet.DomainEvents);
        // So the dead-lettered update, replayed now, is older and changes nothing.
        Assert.Equal(TransitionOutcome.Outdated, wallet.Suspend(WalletAccount.KycPendingReason, _clock, verifiedOn.AddMinutes(30)));
        Assert.Equal(WalletStatus.Active, wallet.Status);
    }

    [Fact]
    public void A_deletion_closes_the_wallet_whenever_it_happened()
    {
        var verifiedOn = _clock.Now.UtcDateTime;
        var wallet = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), _clock, verifiedOn: verifiedOn);

        Assert.Equal(TransitionOutcome.Applied, wallet.Close(_clock, verifiedOn.AddMinutes(-1)));
        Assert.Equal(WalletStatus.Closed, wallet.Status);
        Assert.Equal(verifiedOn, wallet.StatusAsOf); // never moves back
    }

    [Fact]
    public void Suspending_again_for_the_same_reason_changes_nothing_and_a_new_reason_is_recorded()
    {
        var wallet = Wallets.WithBalance(0, _clock);
        wallet.Suspend(WalletAccount.KycPendingReason, _clock);
        wallet.ClearDomainEvents();
        var version = wallet.Version;

        var again = wallet.Suspend(WalletAccount.KycPendingReason, _clock);

        Assert.Equal(TransitionOutcome.AlreadyDone, again);
        Assert.Empty(wallet.DomainEvents);
        Assert.Equal(version, wallet.Version);

        var rejected = wallet.Suspend(WalletAccount.KycRejectedReason, _clock);

        Assert.Equal(TransitionOutcome.Applied, rejected);
        Assert.Equal("kyc-rejected", wallet.StatusReason);
        Assert.IsType<WalletSuspendedDomainEvent>(Assert.Single(wallet.DomainEvents));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_suspension_needs_a_reason(string reason)
    {
        var wallet = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => wallet.Suspend(reason, _clock));
        Assert.Throws<DomainException>(() => wallet.Suspend(new string('x', WalletAccount.MaxStatusReasonLength + 1), _clock));
        Assert.True(wallet.IsActive);
    }

    [Fact]
    public void Reactivating_a_suspended_wallet_lets_money_move_again()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        wallet.Suspend(WalletAccount.KycRejectedReason, _clock);
        wallet.ClearDomainEvents();

        var outcome = wallet.Reactivate(_clock);

        Assert.Equal(TransitionOutcome.Applied, outcome);
        Assert.Equal(WalletStatus.Active, wallet.Status);
        Assert.Null(wallet.StatusReason);
        Assert.IsType<WalletReactivatedDomainEvent>(Assert.Single(wallet.DomainEvents));
        Assert.True(wallet.PlaceHold(Guid.NewGuid(), Money.Of(100), HoldReason.Transfer, Guid.NewGuid(), _clock).IsOpen);
    }

    [Fact]
    public void Reactivating_an_active_wallet_changes_nothing()
    {
        var wallet = Wallets.WithBalance(0, _clock);

        Assert.Equal(TransitionOutcome.AlreadyDone, wallet.Reactivate(_clock));
        Assert.Empty(wallet.DomainEvents);
        Assert.Equal(0, wallet.Version);
    }

    [Fact]
    public void Closing_is_terminal_keeps_the_balance_and_is_idempotent()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);

        var closed = wallet.Close(_clock);

        Assert.Equal(TransitionOutcome.Applied, closed);
        Assert.Equal(WalletStatus.Closed, wallet.Status);
        Assert.Equal(WalletAccount.CustomerDeletedReason, wallet.StatusReason);
        Assert.Equal(Money.Of(1_000), wallet.Balance);
        Assert.Equal(1_000, Assert.IsType<WalletClosedDomainEvent>(Assert.Single(wallet.DomainEvents)).Balance);
        wallet.ClearDomainEvents();
        var version = wallet.Version;

        Assert.Equal(TransitionOutcome.AlreadyDone, wallet.Close(_clock));
        Assert.Equal(TransitionOutcome.Contradicted, wallet.Reactivate(_clock));
        Assert.Equal(TransitionOutcome.Contradicted, wallet.Suspend(WalletAccount.KycPendingReason, _clock));
        Assert.Equal(WalletStatus.Closed, wallet.Status);
        Assert.Empty(wallet.DomainEvents);
        Assert.Equal(version, wallet.Version);
    }

    [Fact]
    public void Holds_already_placed_still_settle_on_a_suspended_or_closed_wallet()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var captured = wallet.PlaceHold(Guid.NewGuid(), Money.Of(400), HoldReason.Withdrawal, Guid.NewGuid(), _clock);
        var released = wallet.PlaceHold(Guid.NewGuid(), Money.Of(100), HoldReason.Transfer, Guid.NewGuid(), _clock);
        wallet.Suspend(WalletAccount.KycPendingReason, _clock);
        wallet.Close(_clock);

        wallet.CaptureHold(captured.Id, _clock);
        wallet.ReleaseHold(released.Id, _clock);
        wallet.TopUp(Guid.NewGuid(), Money.Of(50), _clock); // an approved top-up is always credited
        wallet.ReceiveTransfer(Guid.NewGuid(), Money.Of(25), _clock); // so is a cleared transfer

        Assert.Equal(Money.Of(675), wallet.Balance);
        Assert.Equal(Money.Of(675), wallet.AvailableBalance);
    }
}
