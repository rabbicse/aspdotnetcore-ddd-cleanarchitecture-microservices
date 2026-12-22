using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Sagas;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>A transfer Screening does not answer within <c>Sagas:TransferTimeout</c> is rejected and its hold released.</summary>
public class TransferTimeoutHandlerTests
{
    private readonly Ports _ports = new();
    private readonly SagaOptions _options = new() { TransferTimeout = TimeSpan.FromMinutes(10) };

    private ExpireTransferCommandHandler Handler(TimeProvider? clock = null) => new(
        _ports.Transfers, _ports.Wallets, _ports.UnitOfWork, clock ?? _ports.Clock,
        Microsoft.Extensions.Options.Options.Create(_options), Ports.Log<ExpireTransferCommandHandler>());

    private TransferScreeningResultHandlers ResultHandlers(TimeProvider clock) => new(
        _ports.Transfers, _ports.Wallets, _ports.Receipts, _ports.Ledger, _ports.UnitOfWork, _ports.Topology,
        Microsoft.Extensions.Options.Options.Create(_ports.Sharding), clock, Ports.Log<TransferScreeningResultHandlers>());

    [Fact]
    public async Task A_transfer_past_the_timeout_is_rejected_with_screening_timeout_and_its_hold_released()
    {
        var (sender, transfer) = Waiting();
        var later = new FixedTimeProvider(_ports.Clock.GetUtcNow().AddMinutes(11));

        var result = await Handler(later).Handle(new ExpireTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(Transfer.ScreeningTimeoutReason, transfer.RejectionReason);
        Assert.Equal(Money.Of(10_000), sender.AvailableBalance);
        Assert.Contains(transfer.DomainEvents, e => e is TransferRejectedDomainEvent rejected && rejected.ReasonCode == "screening-timeout");
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_transfer_not_yet_past_the_timeout_is_left_as_is()
    {
        var (sender, transfer) = Waiting();
        var later = new FixedTimeProvider(_ports.Clock.GetUtcNow().AddMinutes(9));

        var result = await Handler(later).Handle(new ExpireTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TransferStatus.Screening, transfer.Status);
        Assert.Equal(Money.Of(7_500), sender.AvailableBalance);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_transfer_that_finished_meanwhile_is_left_as_is_and_a_late_result_after_the_timeout_is_ignored()
    {
        var (sender, transfer) = Waiting();
        var later = new FixedTimeProvider(_ports.Clock.GetUtcNow().AddMinutes(11));
        await Handler(later).Handle(new ExpireTransferCommand(transfer.Id), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();

        var again = await Handler(later).Handle(new ExpireTransferCommand(transfer.Id), CancellationToken.None);
        var lateCleared = await ResultHandlers(later).Handle(new CompleteTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(ResultStatus.Ok, lateCleared.Status);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(Money.Of(10_000), sender.Balance);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_conflict_with_a_screening_result_is_reported_so_the_next_sweep_tries_again()
    {
        var (_, transfer) = Waiting();
        _ports.ConflictOnSave();
        var later = new FixedTimeProvider(_ports.Clock.GetUtcNow().AddMinutes(11));

        var result = await Handler(later).Handle(new ExpireTransferCommand(transfer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task An_unknown_transfer_is_not_found()
    {
        var result = await Handler().Handle(new ExpireTransferCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    private (WalletAccount Sender, Transfer Transfer) Waiting()
    {
        var sender = _ports.Wallet(10_000);
        var recipient = _ports.Wallet();
        var transfer = Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(2_500), _ports.Clock);
        transfer.ClearDomainEvents();
        _ports.Transfers.GetAsync(transfer.Id, Arg.Any<CancellationToken>()).Returns(transfer);
        return (sender, transfer);
    }
}
