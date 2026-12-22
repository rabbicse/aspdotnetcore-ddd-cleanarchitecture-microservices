using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

/// <summary>
/// A transfer that settles in two legs through the clearing accounts (docs/design/11-postgres-sharding-plan.md,
/// section 4): the debit leg on the sender's shard, the credit leg (the receipt) on the recipient's, and its answer.
/// </summary>
public class TwoLegTransferTests
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public void The_debit_leg_captures_the_hold_into_clearing_and_asks_for_the_credit()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);

        var debit = transfer.StartSettlement(sender, _clock);

        Assert.Equal(TransitionOutcome.Applied, debit.Outcome);
        Assert.Null(debit.Receipt);
        Assert.Equal(TransferStatus.Settling, transfer.Status);
        Assert.True(transfer.ViaClearing);
        Assert.False(transfer.IsFinished);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, transfer.CreditRequestedOn);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        Assert.Equal(Money.Zero, recipient.Balance);
        Assert.Collection(debit.Posting!.Entries,
            line => Assert.Equal((LedgerAccount.Wallet, sender.Id, -2_500L), (line.Account, line.WalletId!.Value, line.AmountMinor)),
            line => Assert.Equal((LedgerAccount.Clearing, (Guid?)null, 2_500L), (line.Account, line.WalletId, line.AmountMinor)));
        Assert.Equal(transfer.Id, debit.Posting.Id);
        var asked = Assert.IsType<TransferCreditRequestedDomainEvent>(Assert.Single(transfer.DomainEvents));
        Assert.Equal((transfer.Id, recipient.Id, recipient.CustomerId, 2_500L), (asked.TransferId, asked.RecipientWalletId, asked.RecipientCustomerId, asked.Amount));
    }

    [Fact]
    public void A_settling_transfer_absorbs_screening_again_and_never_times_out()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);
        transfer.StartSettlement(sender, _clock);
        transfer.ClearDomainEvents();
        var version = transfer.Version;

        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.StartSettlement(sender, _clock).Outcome);
        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.Complete(sender, recipient, _clock).Outcome);
        Assert.Equal(TransitionOutcome.Contradicted, transfer.Reject(sender, "late-flag", _clock));
        _clock.Now = _clock.Now.AddDays(1);
        Assert.False(transfer.HasTimedOut(_clock.GetUtcNow().UtcDateTime));
        Assert.Equal(TransitionOutcome.Contradicted, transfer.Expire(sender, TimeSpan.FromMinutes(10), _clock));
        Assert.Equal(TransferStatus.Settling, transfer.Status);
        Assert.Empty(transfer.DomainEvents);
        Assert.Equal(version, transfer.Version);
    }

    [Fact]
    public void The_credit_leg_credits_the_recipient_out_of_clearing_and_answers()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);
        var debit = transfer.StartSettlement(sender, _clock);

        var (receipt, credit) = TransferReceipt.Credit(RequestOf(transfer), recipient, _clock);

        Assert.Equal(TransferReceiptStatus.Credited, receipt.Status);
        Assert.True(receipt.ViaClearing);
        Assert.Equal(transfer.Id, receipt.TransferId);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        Assert.Collection(credit!.Entries,
            line => Assert.Equal((LedgerAccount.Clearing, -2_500L), (line.Account, line.AmountMinor)),
            line => Assert.Equal((recipient.Id, 2_500L), (line.WalletId!.Value, line.AmountMinor)));
        Assert.IsType<TransferCreditedDomainEvent>(Assert.Single(receipt.DomainEvents));
        Assert.IsType<TransferReceivedDomainEvent>(Assert.Single(recipient.DomainEvents, e => e is TransferReceivedDomainEvent));

        // Both legs together: the clearing account nets to zero, every leg balanced on its own.
        var lines = debit.Posting!.Entries.Concat(credit.Entries).ToList();
        Assert.Equal(0, lines.Where(line => line.Account == LedgerAccount.Clearing).Sum(line => line.AmountMinor));
        Assert.Equal(0, lines.Sum(line => line.AmountMinor));

        Assert.Equal(TransitionOutcome.Applied, transfer.ConfirmCredit(_clock));
        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.IsType<TransferCompletedDomainEvent>(transfer.DomainEvents.Last());
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("closed")]
    [InlineData("missing")]
    public void The_credit_leg_refuses_a_wallet_that_cannot_receive(string state)
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);
        transfer.StartSettlement(sender, _clock);
        WalletAccount? here = recipient;
        if (state == "suspended")
        {
            recipient.Suspend(WalletAccount.KycRejectedReason, _clock);
        }
        else if (state == "closed")
        {
            recipient.Close(_clock);
        }
        else
        {
            here = null;
        }

        recipient.ClearDomainEvents();
        var (receipt, credit) = TransferReceipt.Credit(RequestOf(transfer), here, _clock);

        Assert.Null(credit);
        Assert.Equal(TransferReceiptStatus.Refused, receipt.Status);
        Assert.Equal(Transfer.RecipientUnavailableReason, receipt.RefusalReason);
        Assert.Equal(Money.Zero, recipient.Balance);
        Assert.Empty(recipient.DomainEvents);
        var refused = Assert.IsType<TransferCreditRefusedDomainEvent>(Assert.Single(receipt.DomainEvents));
        Assert.Equal(Transfer.RecipientUnavailableReason, refused.ReasonCode);
    }

    [Fact]
    public void A_refused_credit_refunds_the_sender_out_of_clearing_and_rejects_the_transfer()
    {
        var (sender, _, transfer) = Cleared(10_000, 2_500);
        var debit = transfer.StartSettlement(sender, _clock);
        transfer.ClearDomainEvents();

        var refund = transfer.Refund(sender, Transfer.RecipientUnavailableReason, _clock);

        Assert.Equal(TransitionOutcome.Applied, refund.Outcome);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(Transfer.RecipientUnavailableReason, transfer.RejectionReason);
        Assert.Equal(Money.Of(10_000), sender.Balance);
        Assert.Equal(Money.Of(10_000), sender.AvailableBalance);
        Assert.Equal(PostingKind.TransferRefund, refund.Posting!.Kind);
        Assert.Equal(Posting.RefundIdOf(transfer.Id), refund.Posting.Id);
        var clearing = debit.Posting!.Entries.Concat(refund.Posting.Entries).Where(line => line.Account == LedgerAccount.Clearing);
        Assert.Equal(0, clearing.Sum(line => line.AmountMinor));
        Assert.IsType<TransferRejectedDomainEvent>(Assert.Single(transfer.DomainEvents));
        Assert.IsType<TransferRefundedDomainEvent>(sender.DomainEvents.Last());

        // The answer again, or the other answer, changes nothing.
        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.Refund(sender, "again", _clock).Outcome);
        Assert.Equal(TransitionOutcome.Contradicted, transfer.ConfirmCredit(_clock));
        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.Complete(sender, Wallets.WithBalance(0, _clock), _clock).Outcome);
        Assert.Equal(Money.Of(10_000), sender.Balance);
    }

    [Fact]
    public void A_completed_transfer_absorbs_both_answers_again()
    {
        var (sender, _, transfer) = Cleared(10_000, 2_500);
        transfer.StartSettlement(sender, _clock);
        transfer.ConfirmCredit(_clock);
        transfer.ClearDomainEvents();
        var version = transfer.Version;

        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.ConfirmCredit(_clock));
        Assert.Equal(TransitionOutcome.Contradicted, transfer.Refund(sender, "late", _clock).Outcome);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        Assert.Empty(transfer.DomainEvents);
        Assert.Equal(version, transfer.Version);
    }

    [Fact]
    public void Answers_for_a_transfer_that_is_not_settling_contradict()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);

        Assert.Equal(TransitionOutcome.Contradicted, transfer.ConfirmCredit(_clock));
        Assert.Equal(TransitionOutcome.Contradicted, transfer.Refund(sender, "x", _clock).Outcome);

        transfer.Complete(sender, recipient, _clock); // settled in one transaction
        Assert.Equal(TransitionOutcome.Contradicted, transfer.ConfirmCredit(_clock));
        Assert.Equal(TransitionOutcome.Contradicted, transfer.Refund(sender, "x", _clock).Outcome);
    }

    [Fact]
    public void A_credit_unanswered_too_long_is_asked_for_again_a_bounded_number_of_times()
    {
        var (sender, _, transfer) = Cleared(10_000, 2_500);
        transfer.StartSettlement(sender, _clock);
        var settlingSince = transfer.UpdatedOn;
        transfer.ClearDomainEvents();

        Assert.Equal(TransitionOutcome.NotDue, transfer.RequestCreditAgain(_clock.GetUtcNow().UtcDateTime.AddMinutes(-2), 2, _clock));

        for (var resend = 1; resend <= 2; resend++)
        {
            _clock.Now = _clock.Now.AddMinutes(3);
            Assert.Equal(TransitionOutcome.Applied, transfer.RequestCreditAgain(_clock.GetUtcNow().UtcDateTime.AddMinutes(-2), 2, _clock));
            Assert.Equal(resend, transfer.CreditResends);
        }

        _clock.Now = _clock.Now.AddMinutes(3);
        Assert.Equal(TransitionOutcome.NotDue, transfer.RequestCreditAgain(_clock.GetUtcNow().UtcDateTime.AddMinutes(-2), 2, _clock));
        Assert.Equal(2, transfer.DomainEvents.OfType<TransferCreditRequestedDomainEvent>().Count());
        Assert.Equal(TransferStatus.Settling, transfer.Status); // never reversed on a timer
        Assert.Equal(settlingSince, transfer.UpdatedOn);

        transfer.ConfirmCredit(_clock);
        Assert.Equal(TransitionOutcome.AlreadyDone, transfer.RequestCreditAgain(DateTime.MaxValue, 10, _clock));
    }

    [Fact]
    public void A_receipt_answers_again_and_credits_nothing_twice()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);
        transfer.StartSettlement(sender, _clock);
        var (receipt, _) = TransferReceipt.Credit(RequestOf(transfer), recipient, _clock);
        receipt.ClearDomainEvents();

        Assert.Equal(TransitionOutcome.Applied, receipt.AnswerAgain(_clock));

        Assert.IsType<TransferCreditedDomainEvent>(Assert.Single(receipt.DomainEvents));
        Assert.Equal(Money.Of(2_500), recipient.Balance);
    }

    [Fact]
    public void A_one_transaction_receipt_has_nobody_to_answer()
    {
        var (sender, recipient, transfer) = Cleared(10_000, 2_500);
        var receipt = transfer.Complete(sender, recipient, _clock).Receipt!;

        Assert.Equal(TransitionOutcome.AlreadyDone, receipt.AnswerAgain(_clock));
        Assert.Empty(receipt.DomainEvents);
    }

    [Fact]
    public void A_refund_has_its_own_posting_id_derived_from_the_transfer()
    {
        var transferId = Guid.CreateVersion7();

        var refundId = Posting.RefundIdOf(transferId);

        Assert.Equal(refundId, Posting.RefundIdOf(transferId));
        Assert.NotEqual(transferId, refundId);
        Assert.NotEqual(refundId, Posting.RefundIdOf(Guid.CreateVersion7()));
        Assert.Equal(8, refundId.Version);
        Assert.Equal(0b10, refundId.Variant >> 2);
    }

    private (WalletAccount Sender, WalletAccount Recipient, Transfer Transfer) Cleared(long balance, long amount)
    {
        var sender = Wallets.WithBalance(balance, _clock);
        var recipient = Wallets.WithBalance(0, _clock);
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(amount), _clock);
        transfer.ClearDomainEvents();
        sender.ClearDomainEvents();
        return (sender, recipient, transfer);
    }

    private static TransferCreditRequest RequestOf(Transfer transfer) => new(
        transfer.Id, transfer.FromWalletId, transfer.SenderCustomerId, transfer.ToWalletId, transfer.RecipientCustomerId, transfer.Amount);
}
