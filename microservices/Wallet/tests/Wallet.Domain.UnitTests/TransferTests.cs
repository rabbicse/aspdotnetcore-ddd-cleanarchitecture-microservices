using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

public class TransferTests
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public void Requesting_a_transfer_holds_the_senders_money_and_asks_for_screening()
    {
        var sender = Wallets.WithBalance(10_000, _clock);
        var recipient = Wallets.WithBalance(0, _clock);
        var transferId = Guid.NewGuid();

        var transfer = Transfer.Request(transferId, sender, recipient, Money.Of(2_500), _clock);

        Assert.Equal(TransferStatus.Screening, transfer.Status);
        Assert.False(transfer.IsFinished);
        Assert.Equal(sender.Id, transfer.FromWalletId);
        Assert.Equal(sender.CustomerId, transfer.SenderCustomerId);
        Assert.Equal(recipient.Id, transfer.ToWalletId);
        Assert.Equal(recipient.CustomerId, transfer.RecipientCustomerId);
        Assert.Equal(Money.Of(10_000), sender.Balance);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
        var hold = Assert.Single(sender.Holds);
        Assert.Equal(transfer.HoldId, hold.Id);
        Assert.Equal(HoldReason.Transfer, hold.Reason);
        Assert.Equal(transferId, hold.ReasonId);

        var requested = Assert.IsType<TransferRequestedDomainEvent>(Assert.Single(transfer.DomainEvents));
        Assert.Equal(transferId, requested.TransferId);
        Assert.Equal(recipient.CustomerId, requested.RecipientCustomerId);
        Assert.Equal(2_500, requested.Amount);
    }

    [Fact]
    public void Not_enough_available_balance_refuses_the_transfer_and_holds_nothing()
    {
        var sender = Wallets.WithBalance(1_000, _clock);
        var recipient = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(1_001), _clock));

        Assert.Empty(sender.Holds);
        Assert.Equal(Money.Of(1_000), sender.AvailableBalance);
    }

    [Fact]
    public void A_transfer_to_the_same_wallet_or_of_nothing_is_refused()
    {
        var wallet = Wallets.WithBalance(1_000, _clock);
        var other = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => Transfer.Request(Guid.NewGuid(), wallet, wallet, Money.Of(1), _clock));
        Assert.Throws<DomainException>(() => Transfer.Request(Guid.NewGuid(), wallet, other, Money.Zero, _clock));
    }

    [Fact]
    public void Completing_posts_both_wallets_and_the_ledger_balances()
    {
        var (sender, recipient, transfer) = Requested(10_000, 2_500);
        _clock.Now = _clock.Now.AddMinutes(1);

        var posting = transfer.Complete(sender, recipient, _clock);

        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.True(transfer.IsFinished);
        Assert.Equal(_clock.Now.UtcDateTime, transfer.UpdatedOn);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        Assert.Equal(PostingKind.Transfer, posting.Kind);
        Assert.Equal(transfer.Id, posting.Id);
        Assert.Equal(0, posting.Entries.Sum(entry => entry.AmountMinor));
        Assert.Contains(transfer.DomainEvents, e => e is TransferCompletedDomainEvent);
    }

    [Fact]
    public void Rejecting_releases_the_hold_and_keeps_the_reason()
    {
        var (sender, _, transfer) = Requested(10_000, 2_500);

        transfer.Reject(sender, "amount-over-limit", _clock);

        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal("amount-over-limit", transfer.RejectionReason);
        Assert.Equal(Money.Of(10_000), sender.Balance);
        Assert.Equal(Money.Of(10_000), sender.AvailableBalance);
        var rejected = Assert.IsType<TransferRejectedDomainEvent>(transfer.DomainEvents.Last());
        Assert.Equal("amount-over-limit", rejected.ReasonCode);
    }

    [Fact]
    public void A_missing_reason_code_is_recorded_as_unknown()
    {
        var (sender, _, transfer) = Requested(10_000, 2_500);

        transfer.Reject(sender, "  ", _clock);

        Assert.Equal(ReasonCode.Unknown, transfer.RejectionReason);
    }

    [Fact]
    public void A_finished_transfer_cannot_be_completed_or_rejected_again()
    {
        var (sender, recipient, transfer) = Requested(10_000, 2_500);
        transfer.Complete(sender, recipient, _clock);

        Assert.Throws<DomainException>(() => transfer.Complete(sender, recipient, _clock));
        Assert.Throws<DomainException>(() => transfer.Reject(sender, "recipient-flagged", _clock));
        Assert.Equal(Money.Of(7_500), sender.Balance);
    }

    [Fact]
    public void Only_the_transfers_own_wallets_can_be_posted()
    {
        var (sender, recipient, transfer) = Requested(10_000, 2_500);
        var stranger = Wallets.WithBalance(0, _clock);

        Assert.Throws<DomainException>(() => transfer.Complete(sender, stranger, _clock));
        Assert.Throws<DomainException>(() => transfer.Complete(recipient, sender, _clock));
        Assert.Throws<DomainException>(() => transfer.Reject(stranger, "x", _clock));
        Assert.Equal(TransferStatus.Screening, transfer.Status);
    }

    private (WalletAccount Sender, WalletAccount Recipient, Transfer Transfer) Requested(long balance, long amount)
    {
        var sender = Wallets.WithBalance(balance, _clock);
        var recipient = Wallets.WithBalance(0, _clock);
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(amount), _clock);
        return (sender, recipient, transfer);
    }

    [Fact]
    public void Expiring_rejects_with_screening_timeout_and_releases_the_hold()
    {
        var clock = new FixedTimeProvider();
        var sender = Wallets.WithBalance(10_000, clock);
        var recipient = Wallets.WithBalance(0, clock);
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(2_500), clock);
        var requestedAt = clock.Now.UtcDateTime;

        Assert.False(transfer.HasTimedOut(requestedAt.AddSeconds(-1)));
        Assert.True(transfer.HasTimedOut(requestedAt));

        transfer.Expire(sender, clock);

        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal("screening-timeout", transfer.RejectionReason);
        Assert.Equal(Money.Of(10_000), sender.AvailableBalance);
        Assert.False(transfer.HasTimedOut(requestedAt.AddHours(1))); // finished: never again
        Assert.Throws<Wallet.Domain.SeedWork.DomainException>(() => transfer.Expire(sender, clock));
    }
}
