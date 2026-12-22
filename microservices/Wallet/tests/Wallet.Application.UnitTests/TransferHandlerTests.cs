using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

public class TransferHandlerTests
{
    private readonly Ports _ports = new();

    private RequestTransferCommandHandler RequestHandler() => new(
        _ports.Wallets, _ports.Directory, _ports.Transfers, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<RequestTransferCommandHandler>());

    private TransferScreeningResultHandlers ResultHandlers() => new(
        _ports.Transfers, _ports.Wallets, _ports.Receipts, _ports.Ledger, _ports.UnitOfWork, _ports.Topology,
        Microsoft.Extensions.Options.Options.Create(_ports.Sharding), _ports.Clock, Ports.Log<TransferScreeningResultHandlers>());

    [Fact]
    public async Task A_transfer_holds_the_senders_money_and_is_stored_in_screening()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        Transfer? added = null;
        _ports.Transfers.Add(Arg.Do<Transfer>(t => added = t));

        var result = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.NotNull(added);
        Assert.Equal(added.Id, result.Value.Body!.TransferId);
        Assert.Equal("Screening", result.Value.Body.Status);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
        Assert.Equal(202, Assert.Single(_ports.Idempotency.Added).StatusCode);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_repeated_request_replays_the_transfer_and_holds_nothing_more()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        var first = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        var again = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Replayed, again.Value.Outcome);
        Assert.Equal(first.Value.Body, again.Value.Body);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
        _ports.Transfers.ReceivedWithAnyArgs(1).Add(default!);
        Assert.Equal(first.Value.Body!.TransferId, _ports.Idempotency.Saved.Values.Single().ResourceId);
    }

    [Fact]
    public async Task An_expired_key_is_a_new_transfer_and_its_row_is_reused()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        var old = IdempotencyRecord.Completed(
            $"transfer:{sender.Id}:key-1", "old-request", Guid.NewGuid(), 202, "{}",
            _ports.Clock.GetUtcNow().UtcDateTime.AddDays(-3), TimeSpan.FromHours(24));
        _ports.Idempotency.Saved[old.Key] = old;

        var result = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Empty(_ports.Idempotency.Added);
        Assert.Equal(result.Value.Body!.TransferId, old.ResourceId);
        Assert.Equal(202, old.StatusCode);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
    }

    [Fact]
    public async Task A_recipient_whose_wallet_is_not_active_is_a_conflict_and_nothing_is_held()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        recipient.Suspend(WalletAccount.KycRejectedReason, _ports.Clock);

        var result = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Empty(sender.Holds);
        _ports.Transfers.DidNotReceiveWithAnyArgs().Add(default!);
        Assert.Empty(_ports.Idempotency.Added);
    }

    [Fact]
    public async Task Not_enough_money_is_a_conflict_and_nothing_is_stored()
    {
        var sender = _ports.Wallet(1_000);
        var recipient = _ports.Wallet();

        var result = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, recipient.Id, 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _ports.Transfers.DidNotReceiveWithAnyArgs().Add(default!);
        Assert.Empty(_ports.Idempotency.Added);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_unknown_recipient_is_not_found()
    {
        var sender = _ports.Wallet(10_000);

        var result = await RequestHandler().Handle(
            new RequestTransferCommand(sender.Id, Guid.NewGuid(), 2_500, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Empty(sender.Holds);
    }

    [Fact]
    public void The_validator_refuses_a_transfer_to_the_same_wallet()
    {
        var wallet = Guid.NewGuid();

        var validation = new RequestTransferCommandValidator().Validate(new RequestTransferCommand(wallet, wallet, 1, "k"));

        Assert.Contains(validation.Errors, e => e.PropertyName == nameof(RequestTransferCommand.ToWalletId));
    }

    [Fact]
    public async Task Cleared_posts_both_wallets_and_the_ledger()
    {
        var (sender, recipient, transfer) = Requested();

        var result = await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        Assert.Equal(Money.Of(2_500), recipient.Balance);
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Id == transfer.Id && p.Entries.Sum(e => e.AmountMinor) == 0));
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Flagged_releases_the_hold()
    {
        var (sender, _, transfer) = Requested();

        var result = await ResultHandlers().Handle(
            new RejectTransferCommand(transfer.Id, "recipient-flagged"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal("recipient-flagged", transfer.RejectionReason);
        Assert.Equal(Money.Of(10_000), sender.AvailableBalance);
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
    }

    [Fact]
    public async Task A_result_for_a_finished_transfer_changes_nothing()
    {
        var (sender, _, transfer) = Requested();
        await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();
        _ports.Ledger.ClearReceivedCalls();

        var late = await ResultHandlers().Handle(new RejectTransferCommand(transfer.Id, "amount-over-limit"), CancellationToken.None);
        var repeated = await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, late.Status);
        Assert.Equal(ResultStatus.Ok, repeated.Status);
        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.Equal(Money.Of(7_500), sender.Balance);
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_unknown_transfer_is_not_found()
    {
        var result = await ResultHandlers().Handle(new CompleteTransferCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task A_concurrency_conflict_is_reported_so_the_consumer_retries()
    {
        var (_, _, transfer) = Requested();
        _ports.ConflictOnSave();

        var result = await ResultHandlers().Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    private (WalletAccount Sender, WalletAccount Recipient, Transfer Transfer) Requested()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(2_500), _ports.Clock);
        _ports.Transfers.GetAsync(transfer.Id, Arg.Any<CancellationToken>()).Returns(transfer);
        return (sender, recipient, transfer);
    }
}
