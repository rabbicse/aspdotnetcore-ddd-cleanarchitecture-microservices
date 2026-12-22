using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>KYC's later changes to a customer suspend (updated, rejected) or close (deleted) the customer's wallet.</summary>
public class WalletLifecycleHandlerTests
{
    private readonly Ports _ports = new();

    private WalletLifecycleHandlers Handlers() => new(
        _ports.Wallets, _ports.UnitOfWork, _ports.Clock, Ports.Log<WalletLifecycleHandlers>());

    [Fact]
    public async Task Suspending_stops_new_money_movements_in_one_save()
    {
        var wallet = _ports.Wallet(10_000);

        var result = await Handlers().Handle(
            new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycPendingReason), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(WalletStatus.Suspended, wallet.Status);
        Assert.Equal(WalletAccount.KycPendingReason, wallet.StatusReason);
        Assert.Equal(Money.Of(10_000), wallet.Balance);
        Assert.Contains(wallet.DomainEvents, e => e is WalletSuspendedDomainEvent);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_same_suspension_again_saves_nothing()
    {
        var wallet = _ports.Wallet();
        await Handlers().Handle(new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycRejectedReason), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();

        var again = await Handlers().Handle(
            new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycRejectedReason), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_replayed_older_fact_saves_nothing_and_leaves_the_wallet_as_it_is()
    {
        var wallet = _ports.Wallet();
        var newer = _ports.Clock.GetUtcNow().UtcDateTime.AddMinutes(10);
        await Handlers().Handle(
            new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycRejectedReason, newer), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();

        var replayed = await Handlers().Handle(
            new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycPendingReason, newer.AddMinutes(-5)), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, replayed.Status);
        Assert.Equal(WalletAccount.KycRejectedReason, wallet.StatusReason);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_customer_without_a_wallet_needs_nothing()
    {
        var suspended = await Handlers().Handle(
            new SuspendWalletCommand(Guid.NewGuid(), WalletAccount.KycPendingReason), CancellationToken.None);
        var closed = await Handlers().Handle(new CloseWalletCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, suspended.Status);
        Assert.Equal(ResultStatus.Ok, closed.Status);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Closing_is_final_and_a_later_suspension_changes_nothing()
    {
        var wallet = _ports.Wallet(10_000);

        var closed = await Handlers().Handle(new CloseWalletCommand(wallet.CustomerId), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();
        var suspended = await Handlers().Handle(
            new SuspendWalletCommand(wallet.CustomerId, WalletAccount.KycPendingReason), CancellationToken.None);
        var again = await Handlers().Handle(new CloseWalletCommand(wallet.CustomerId), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, closed.Status);
        Assert.Equal(ResultStatus.Ok, suspended.Status);
        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(WalletStatus.Closed, wallet.Status);
        Assert.Contains(wallet.DomainEvents, e => e is WalletClosedDomainEvent);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_conflicting_save_is_a_conflict_so_the_consumer_retries()
    {
        var wallet = _ports.Wallet();
        _ports.ConflictOnSave();

        var result = await Handlers().Handle(new CloseWalletCommand(wallet.CustomerId), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public void The_validators_need_a_customer_and_a_short_reason()
    {
        Assert.True(new SuspendWalletCommandValidator().Validate(new SuspendWalletCommand(Guid.NewGuid(), "kyc-pending")).IsValid);
        Assert.False(new SuspendWalletCommandValidator().Validate(new SuspendWalletCommand(Guid.Empty, "kyc-pending")).IsValid);
        Assert.False(new SuspendWalletCommandValidator().Validate(new SuspendWalletCommand(Guid.NewGuid(), "")).IsValid);
        Assert.False(new SuspendWalletCommandValidator()
            .Validate(new SuspendWalletCommand(Guid.NewGuid(), new string('x', WalletAccount.MaxStatusReasonLength + 1))).IsValid);
        Assert.False(new CloseWalletCommandValidator().Validate(new CloseWalletCommand(Guid.Empty)).IsValid);
    }
}
