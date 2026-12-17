using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

public class TopUpWalletCommandHandlerTests
{
    private readonly Ports _ports = new();

    private TopUpWalletCommandHandler Handler() => new(
        _ports.Wallets, _ports.Ledger, _ports.Idempotency, _ports.CardGateway, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, Ports.Log<TopUpWalletCommandHandler>());

    [Fact]
    public async Task A_top_up_charges_the_card_credits_the_wallet_books_the_ledger_and_stores_the_key()
    {
        var wallet = _ports.Wallet();

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        var body = result.Value.Body!;
        Assert.Equal(wallet.Id, body.WalletId);
        Assert.Equal(5_000, body.Amount);
        Assert.Equal(5_000, body.Balance);
        Assert.Equal(5_000, body.AvailableBalance);
        Assert.Equal("BDT", body.Currency);
        Assert.Equal(Money.Of(5_000), wallet.Balance);

        await _ports.CardGateway.Received(1).ChargeAsync(body.TopUpId, 5_000, "BDT", Arg.Any<CancellationToken>());
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Id == body.TopUpId && p.Kind == PostingKind.TopUp));
        var stored = Assert.Single(_ports.Idempotency.Staged);
        Assert.Equal($"top-up:{wallet.Id}:key-1", stored.Key);
        Assert.Equal(201, stored.StatusCode);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_same_key_and_request_replay_the_first_response_and_change_nothing()
    {
        var wallet = _ports.Wallet();
        var first = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);
        _ports.Idempotency.Commit();
        _ports.CardGateway.ClearReceivedCalls();
        _ports.UnitOfWork.ClearReceivedCalls();

        var again = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Replayed, again.Value.Outcome);
        Assert.Equal(first.Value.Body, again.Value.Body);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
        await _ports.CardGateway.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default!, default);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task The_same_key_with_another_amount_is_refused()
    {
        var wallet = _ports.Wallet();
        await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);
        _ports.Idempotency.Commit();

        var reused = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 6_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.KeyReused, reused.Value.Outcome);
        Assert.Null(reused.Value.Body);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    [Fact]
    public async Task The_same_key_on_another_wallet_is_another_request()
    {
        var first = _ports.Wallet();
        var second = _ports.Wallet();
        await Handler().Handle(new TopUpWalletCommand(first.Id, 5_000, "key-1"), CancellationToken.None);
        _ports.Idempotency.Commit();

        var result = await Handler().Handle(new TopUpWalletCommand(second.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(Money.Of(5_000), second.Balance);
    }

    [Fact]
    public async Task A_retry_after_a_failed_save_charges_the_same_top_up_id()
    {
        var wallet = _ports.Wallet();
        _ports.ConflictOnSave();
        var failed = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);
        _ports.UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);
        var fresh = _ports.Wallet(); // the retry runs in a new scope: a freshly loaded wallet
        _ports.Wallets.GetAsync(wallet.Id, Arg.Any<CancellationToken>()).Returns(fresh);

        var retried = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, failed.Status);
        Assert.Equal(ResultStatus.Ok, retried.Status);
        var charged = _ports.CardGateway.ReceivedCalls().Select(call => (Guid)call.GetArguments()[0]!).ToList();
        Assert.Equal(2, charged.Count);
        Assert.Equal(charged[0], charged[1]);
        Assert.Equal(IdempotencyKeys.DeterministicId($"top-up:{wallet.Id}:key-1"), retried.Value.Body!.TopUpId);
    }

    [Fact]
    public async Task An_unknown_wallet_is_not_found()
    {
        var result = await Handler().Handle(new TopUpWalletCommand(Guid.NewGuid(), 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Empty(_ports.Idempotency.Staged);
    }

    [Fact]
    public async Task A_declined_card_credits_nothing()
    {
        var wallet = _ports.Wallet();
        _ports.CardGateway.ChargeAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new CardCharge(false, "ref", "insufficient-funds"));

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(Money.Zero, wallet.Balance);
        Assert.Empty(_ports.Idempotency.Staged);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_concurrency_conflict_is_a_conflict()
    {
        var wallet = _ports.Wallet();
        _ports.ConflictOnSave();

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100_000_001)]
    public void The_validator_refuses_an_amount_out_of_range(long amount)
    {
        var validation = new TopUpWalletCommandValidator().Validate(new TopUpWalletCommand(Guid.NewGuid(), amount, "k"));

        Assert.Contains(validation.Errors, e => e.PropertyName == nameof(TopUpWalletCommand.Amount));
    }

    [Fact]
    public void The_validator_accepts_the_largest_top_up_and_requires_a_key()
    {
        Assert.True(new TopUpWalletCommandValidator().Validate(new TopUpWalletCommand(Guid.NewGuid(), 100_000_000, "k")).IsValid);
        Assert.False(new TopUpWalletCommandValidator().Validate(new TopUpWalletCommand(Guid.NewGuid(), 1, "")).IsValid);
        Assert.False(new TopUpWalletCommandValidator().Validate(new TopUpWalletCommand(Guid.NewGuid(), 1, new string('k', 201))).IsValid);
    }
}
