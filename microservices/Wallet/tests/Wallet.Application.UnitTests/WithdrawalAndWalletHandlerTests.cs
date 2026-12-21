using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UnitTests;

public class WithdrawalHandlerTests
{
    private readonly Ports _ports = new();

    private RequestWithdrawalCommandHandler RequestHandler() => new(
        _ports.Wallets, _ports.Withdrawals, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<RequestWithdrawalCommandHandler>());

    private PayoutResultHandlers ResultHandlers() => new(
        _ports.Withdrawals, _ports.Wallets, _ports.Ledger, _ports.UnitOfWork, _ports.Clock,
        Ports.Log<PayoutResultHandlers>());

    [Fact]
    public async Task A_withdrawal_holds_the_money_and_waits_for_the_payout()
    {
        var wallet = _ports.Wallet(10_000);

        var result = await RequestHandler().Handle(
            new RequestWithdrawalCommand(wallet.Id, 4_000, "bank-ref-1", "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal("PayoutPending", result.Value.Body!.Status);
        Assert.Equal(Money.Of(6_000), wallet.AvailableBalance);
        _ports.Withdrawals.Received(1).Add(Arg.Is<Withdrawal>(w => w.Id == result.Value.Body.WithdrawalId));
        Assert.StartsWith($"withdrawal:{wallet.Id}:", Assert.Single(_ports.Idempotency.Added).Key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Not_enough_money_is_a_conflict()
    {
        var wallet = _ports.Wallet(1_000);

        var result = await RequestHandler().Handle(
            new RequestWithdrawalCommand(wallet.Id, 4_000, "bank-ref-1", "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _ports.Withdrawals.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task Payout_succeeded_captures_the_hold_and_books_the_ledger()
    {
        var (wallet, withdrawal) = Requested();

        var result = await ResultHandlers().Handle(new CompleteWithdrawalCommand(withdrawal.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(WithdrawalStatus.Completed, withdrawal.Status);
        Assert.Equal(Money.Of(6_000), wallet.Balance);
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Kind == PostingKind.Withdrawal && p.Id == withdrawal.Id));
    }

    [Fact]
    public async Task Payout_failed_releases_the_hold_and_a_late_success_changes_nothing()
    {
        var (wallet, withdrawal) = Requested();

        await ResultHandlers().Handle(new FailWithdrawalCommand(withdrawal.Id, "bank-declined"), CancellationToken.None);
        var late = await ResultHandlers().Handle(new CompleteWithdrawalCommand(withdrawal.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, late.Status);
        Assert.Equal(WithdrawalStatus.Failed, withdrawal.Status);
        Assert.Equal("bank-declined", withdrawal.FailureReason);
        Assert.Equal(Money.Of(10_000), wallet.Balance);
        Assert.Equal(Money.Of(10_000), wallet.AvailableBalance);
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
    }

    [Fact]
    public async Task An_unknown_withdrawal_is_not_found()
    {
        var result = await ResultHandlers().Handle(new FailWithdrawalCommand(Guid.NewGuid(), "x"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    private (WalletAccount Wallet, Withdrawal Withdrawal) Requested()
    {
        var wallet = _ports.Wallet(10_000);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(4_000), "ref", _ports.Clock);
        _ports.Withdrawals.GetAsync(withdrawal.Id, Arg.Any<CancellationToken>()).Returns(withdrawal);
        return (wallet, withdrawal);
    }
}

public class OpenWalletCommandHandlerTests
{
    private readonly Ports _ports = new();

    private OpenWalletCommandHandler Handler() => new(
        _ports.Customers, _ports.Wallets, _ports.UnitOfWork, _ports.Clock, Ports.Log<OpenWalletCommandHandler>());

    [Fact]
    public async Task A_verified_customer_is_recorded_and_gets_an_empty_wallet()
    {
        var customerId = Guid.NewGuid();
        WalletAccount? opened = null;
        _ports.Wallets.Add(Arg.Do<WalletAccount>(w => opened = w));

        var result = await Handler().Handle(new OpenWalletCommand(customerId, _ports.Clock.GetUtcNow().UtcDateTime), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        _ports.Customers.Received(1).Add(Arg.Is<VerifiedCustomer>(c => c.CustomerId == customerId));
        Assert.NotNull(opened);
        Assert.Equal(opened.Id, result.Value);
        Assert.Equal(customerId, opened.CustomerId);
        Assert.Contains(opened.DomainEvents, e => e is WalletOpenedDomainEvent);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_customer_with_a_wallet_keeps_it()
    {
        var existing = _ports.Wallet();
        _ports.Customers.FindAsync(existing.CustomerId, Arg.Any<CancellationToken>())
            .Returns(VerifiedCustomer.Record(existing.CustomerId, _ports.Clock.GetUtcNow().UtcDateTime));

        // The same verification redelivered (the wallet was opened on it).
        var result = await Handler().Handle(new OpenWalletCommand(existing.CustomerId, existing.StatusAsOf!.Value), CancellationToken.None);

        Assert.Equal(existing.Id, result.Value);
        _ports.Wallets.DidNotReceiveWithAnyArgs().Add(default!);
        _ports.Customers.DidNotReceiveWithAnyArgs().Add(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Verifying_a_customer_again_reactivates_the_suspended_wallet()
    {
        var existing = _ports.Wallet();
        existing.Suspend(WalletAccount.KycPendingReason, _ports.Clock);
        existing.ClearDomainEvents();
        _ports.Customers.FindAsync(existing.CustomerId, Arg.Any<CancellationToken>())
            .Returns(VerifiedCustomer.Record(existing.CustomerId, _ports.Clock.GetUtcNow().UtcDateTime));

        var result = await Handler().Handle(new OpenWalletCommand(existing.CustomerId, DateTime.UtcNow), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(existing.Id, result.Value);
        Assert.Equal(WalletStatus.Active, existing.Status);
        Assert.Contains(existing.DomainEvents, e => e is WalletReactivatedDomainEvent);
        _ports.Wallets.DidNotReceiveWithAnyArgs().Add(default!);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_closed_wallet_stays_closed_when_the_customer_is_verified_again()
    {
        var existing = _ports.Wallet();
        existing.Close(_ports.Clock);
        _ports.Customers.FindAsync(existing.CustomerId, Arg.Any<CancellationToken>())
            .Returns(VerifiedCustomer.Record(existing.CustomerId, _ports.Clock.GetUtcNow().UtcDateTime));

        var result = await Handler().Handle(new OpenWalletCommand(existing.CustomerId, DateTime.UtcNow), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(WalletStatus.Closed, existing.Status);
        _ports.Wallets.DidNotReceiveWithAnyArgs().Add(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_wallet_opened_at_the_same_moment_is_a_conflict_for_a_retry()
    {
        _ports.ConflictOnSave();

        var result = await Handler().Handle(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task The_wallet_and_the_customer_belong_to_the_owner_from_kyc()
    {
        var customerId = Guid.NewGuid();
        WalletAccount? opened = null;
        _ports.Wallets.Add(Arg.Do<WalletAccount>(w => opened = w));

        await Handler().Handle(new OpenWalletCommand(customerId, DateTime.UtcNow, "chabi-user-1"), CancellationToken.None);

        _ports.Customers.Received(1).Add(Arg.Is<VerifiedCustomer>(c => c.OwnerId == "chabi-user-1"));
        Assert.Equal("chabi-user-1", opened?.OwnerId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_owner_is_invalid(string ownerId)
    {
        var validator = new OpenWalletCommandValidator();

        Assert.False(validator.Validate(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow, ownerId)).IsValid);
        Assert.True(validator.Validate(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow)).IsValid);
    }
}
