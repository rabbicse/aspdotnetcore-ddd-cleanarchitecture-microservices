using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>Which way a cleared transfer settles, and the handlers of its two legs.</summary>
public class TransferLegHandlerTests
{
    private readonly Ports _ports = new();

    private TransferScreeningResultHandlers ResultHandlers() => new(
        _ports.Transfers, _ports.Wallets, _ports.Receipts, _ports.Ledger, _ports.UnitOfWork, _ports.Topology,
        Microsoft.Extensions.Options.Options.Create(_ports.Sharding), _ports.Clock, Ports.Log<TransferScreeningResultHandlers>());

    private TransferLegHandlers LegHandlers() => new(
        _ports.Transfers, _ports.Receipts, _ports.Wallets, _ports.Ledger, _ports.UnitOfWork, _ports.Clock,
        Microsoft.Extensions.Options.Options.Create(_ports.Sagas), Ports.Log<TransferLegHandlers>());

    [Fact]
    public async Task Wallets_on_one_shard_settle_in_one_transaction_with_the_recipients_receipt()
    {
        var (_, recipient, transfer) = Requested();

        await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.False(transfer.ViaClearing);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        _ports.Receipts.Received(1).Add(Arg.Is<TransferReceipt>(r => r.Id == transfer.Id && r.Status == TransferReceiptStatus.Credited && !r.ViaClearing));
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Entries.All(e => e.Account == LedgerAccount.Wallet)));
    }

    [Theory]
    [InlineData(false, false)] // the recipient is on another physical shard
    [InlineData(true, true)] // one shard, the two-leg path forced
    public async Task Otherwise_the_debit_leg_runs_on_the_senders_shard(bool sameShard, bool forced)
    {
        _ports.Topology.ShareAPhysicalShard(Arg.Any<Guid>(), Arg.Any<Guid>()).Returns(sameShard);
        _ports.Sharding.ForceTwoLegTransfers = forced;
        var (sender, recipient, transfer) = Requested();

        var result = await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TransferStatus.Settling, transfer.Status);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        Assert.Equal(Money.Zero, recipient.Balance);
        await _ports.Wallets.DidNotReceive().GetAsync(recipient.Id, Arg.Any<CancellationToken>()); // never touched here
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Entries.Any(e => e.Account == LedgerAccount.Clearing && e.AmountMinor == 2_500)));
        _ports.Receipts.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task The_credit_leg_credits_the_recipient_and_keeps_the_receipt()
    {
        var (_, recipient, transfer) = Requested();

        var result = await LegHandlers().Handle(CreditOf(transfer), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        _ports.Receipts.Received(1).Add(Arg.Is<TransferReceipt>(r => r.Status == TransferReceiptStatus.Credited && r.ViaClearing));
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Entries.Any(e => e.Account == LedgerAccount.Clearing && e.AmountMinor == -2_500)));
    }

    [Fact]
    public async Task A_credit_asked_for_again_is_answered_again_and_credits_nothing()
    {
        var (_, recipient, transfer) = Requested();
        TransferReceipt? kept = null;
        _ports.Receipts.Add(Arg.Do<TransferReceipt>(r => kept = r));
        await LegHandlers().Handle(CreditOf(transfer), CancellationToken.None);
        _ports.Receipts.GetAsync(transfer.Id, Arg.Any<CancellationToken>()).Returns(kept);
        kept!.ClearDomainEvents();
        _ports.Ledger.ClearReceivedCalls();

        var again = await LegHandlers().Handle(CreditOf(transfer), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        Assert.IsType<TransferCreditedDomainEvent>(Assert.Single(kept.DomainEvents));
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
    }

    [Fact]
    public async Task The_answers_complete_or_refund_the_settling_transfer()
    {
        _ports.Sharding.ForceTwoLegTransfers = true;
        var (sender, _, credited) = Requested();
        await ResultHandlers().Handle(new CompleteTransferCommand(credited.Id), CancellationToken.None);
        var (_, _, refused) = Requested(sender);
        await ResultHandlers().Handle(new CompleteTransferCommand(refused.Id), CancellationToken.None);

        await LegHandlers().Handle(new ConfirmTransferCreditCommand(credited.Id, credited.SenderCustomerId), CancellationToken.None);
        await LegHandlers().Handle(
            new RefuseTransferCreditCommand(refused.Id, refused.SenderCustomerId, Transfer.RecipientUnavailableReason), CancellationToken.None);

        Assert.Equal(TransferStatus.Completed, credited.Status);
        Assert.Equal(TransferStatus.Rejected, refused.Status);
        Assert.Equal(Money.Of(7_500), sender.Balance); // 10,000 − 2,500 credited; the refused 2,500 came back
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Kind == PostingKind.TransferRefund && p.Id == Posting.RefundIdOf(refused.Id)));
    }

    [Fact]
    public async Task The_credit_is_asked_for_again_only_when_due()
    {
        _ports.Sharding.ForceTwoLegTransfers = true;
        var (_, _, transfer) = Requested();
        await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        var notDue = await LegHandlers().Handle(new ResendTransferCreditCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(TransitionOutcome.NotDue, notDue.Value);
        Assert.Equal(0, transfer.CreditResends);
    }

    private (WalletAccount Sender, WalletAccount Recipient, Transfer Transfer) Requested(WalletAccount? sender = null)
    {
        sender ??= _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(2_500), _ports.Clock);
        _ports.Transfers.GetAsync(transfer.Id, Arg.Any<CancellationToken>()).Returns(transfer);
        return (sender, recipient, transfer);
    }

    private static CreditTransferCommand CreditOf(Transfer transfer) => new(
        transfer.Id, transfer.FromWalletId, transfer.SenderCustomerId, transfer.ToWalletId, transfer.RecipientCustomerId,
        transfer.Amount.MinorUnits, transfer.Amount.Currency);
}
