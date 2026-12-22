using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>Case 3, asynchronous: the request (202, one transaction) and the card gateway's answers.</summary>
public class TopUpHandlerTests
{
    private readonly Ports _ports = new();

    private TopUpWalletCommandHandler RequestHandler() => new(
        _ports.Wallets, _ports.TopUps, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<TopUpWalletCommandHandler>());

    private CardChargeResultHandlers ResultHandlers() => new(
        _ports.TopUps, _ports.Wallets, _ports.Ledger, _ports.UnitOfWork, _ports.Clock, Ports.Log<CardChargeResultHandlers>());

    // ---- the request ----------------------------------------------------------------------------

    [Fact]
    public async Task A_top_up_is_stored_pending_with_its_key_and_the_202_answer_in_one_save_and_credits_nothing()
    {
        var wallet = _ports.Wallet();
        TopUp? added = null;
        _ports.TopUps.Add(Arg.Do<TopUp>(topUp => added = topUp));

        var result = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.NotNull(added);
        Assert.Equal(added.Id, result.Value.Body!.TopUpId);
        Assert.Equal("Pending", result.Value.Body.Status);
        Assert.Equal(TopUpStatus.Pending, added.Status);
        Assert.Equal(Money.Of(5_000), added.Amount);
        Assert.Contains(added.DomainEvents, e => e is TopUpRequestedDomainEvent requested && requested.Amount == 5_000);

        Assert.Equal(Money.Zero, wallet.Balance); // credited only when the card gateway approves
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);

        var stored = Assert.Single(_ports.Idempotency.Saved.Values);
        Assert.Equal($"top-up:{wallet.Id}:key-1", stored.Key);
        Assert.Equal(202, stored.StatusCode);
        Assert.Equal(added.Id, stored.ResourceId);
        Assert.Equal(_ports.Clock.GetUtcNow().UtcDateTime.AddHours(24), stored.ExpiresOn);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_same_key_and_request_replay_the_first_answer_and_store_nothing_more()
    {
        var wallet = _ports.Wallet();
        var first = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();

        var again = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Replayed, again.Value.Outcome);
        Assert.Equal(first.Value.Body, again.Value.Body);
        _ports.TopUps.ReceivedWithAnyArgs(1).Add(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task The_same_key_with_another_amount_is_refused()
    {
        var wallet = _ports.Wallet();
        await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        var reused = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 6_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.KeyReused, reused.Value.Outcome);
        Assert.Null(reused.Value.Body);
        _ports.TopUps.ReceivedWithAnyArgs(1).Add(default!);
    }

    [Fact]
    public async Task The_same_key_on_another_wallet_is_another_request()
    {
        var first = _ports.Wallet();
        var second = _ports.Wallet();
        await RequestHandler().Handle(new TopUpWalletCommand(first.Id, 5_000, "key-1"), CancellationToken.None);

        var result = await RequestHandler().Handle(new TopUpWalletCommand(second.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(2, _ports.Idempotency.Saved.Count);
    }

    [Fact]
    public async Task An_expired_key_answers_nothing_and_is_reused_for_a_new_top_up()
    {
        var wallet = _ports.Wallet();
        var old = IdempotencyRecord.Completed(
            $"top-up:{wallet.Id}:key-1", "another-request", Guid.NewGuid(), 202, "{}",
            _ports.Clock.GetUtcNow().UtcDateTime.AddDays(-2), TimeSpan.FromHours(24));
        _ports.Idempotency.Saved[old.Key] = old;

        var result = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Same(old, Assert.Single(_ports.Idempotency.Saved.Values)); // the row is reused, not added
        Assert.Empty(_ports.Idempotency.Added);
        Assert.Equal(result.Value.Body!.TopUpId, old.ResourceId);
        Assert.Equal(202, old.StatusCode);
        Assert.False(old.IsExpired(_ports.Clock.GetUtcNow().UtcDateTime));
    }

    [Fact]
    public async Task A_key_lifetime_from_the_options_sets_the_expiry()
    {
        _ports.IdempotencySettings.KeyLifetime = TimeSpan.FromHours(2);
        var wallet = _ports.Wallet();

        await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(_ports.Clock.GetUtcNow().UtcDateTime.AddHours(2), _ports.Idempotency.Saved.Values.Single().ExpiresOn);
    }

    [Fact]
    public async Task An_unknown_wallet_is_not_found()
    {
        var result = await RequestHandler().Handle(new TopUpWalletCommand(Guid.NewGuid(), 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Empty(_ports.Idempotency.Added);
        _ports.TopUps.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task A_wallet_that_is_not_active_cannot_be_topped_up()
    {
        var wallet = _ports.Wallet();
        wallet.Suspend(WalletAccount.KycPendingReason, _ports.Clock);

        var result = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _ports.TopUps.DidNotReceiveWithAnyArgs().Add(default!);
        Assert.Empty(_ports.Idempotency.Added);
    }

    [Fact]
    public async Task A_racing_request_with_the_same_key_is_a_conflict()
    {
        var wallet = _ports.Wallet();
        _ports.ConflictOnSave();

        var result = await RequestHandler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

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

    // ---- the card gateway's answer -----------------------------------------------------------------

    [Fact]
    public async Task An_approval_credits_the_wallet_posts_the_ledger_and_completes_the_top_up()
    {
        var (wallet, topUp) = Pending(5_000);

        var result = await ResultHandlers().Handle(
            new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "fake-card-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TopUpStatus.Completed, topUp.Status);
        Assert.Equal("fake-card-1", topUp.CardReference);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
        Assert.Contains(wallet.DomainEvents, e => e is WalletToppedUpDomainEvent toppedUp && toppedUp.TopUpId == topUp.Id && toppedUp.Balance == 5_000);
        _ports.Ledger.Received(1).Append(Arg.Is<Posting>(p => p.Id == topUp.Id && p.Kind == PostingKind.TopUp));
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_repeated_approval_credits_nothing_more()
    {
        var (wallet, topUp) = Pending(5_000);
        await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "ref"), CancellationToken.None);
        _ports.Ledger.ClearReceivedCalls();
        _ports.UnitOfWork.ClearReceivedCalls();

        var again = await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "ref"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_approval_for_another_amount_is_an_error_and_credits_nothing()
    {
        var (wallet, topUp) = Pending(5_000);

        var result = await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 9_000, "BDT", "ref"), CancellationToken.None);

        Assert.Equal(ResultStatus.Error, result.Status);
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(Money.Zero, wallet.Balance);
    }

    [Fact]
    public async Task A_decline_credits_nothing_and_raises_the_declined_event()
    {
        var (wallet, topUp) = Pending(5_000);

        var result = await ResultHandlers().Handle(new DeclineTopUpCommand(topUp.Id, "card-declined"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(TopUpStatus.Declined, topUp.Status);
        Assert.Equal("card-declined", topUp.DeclineReason);
        Assert.Equal(Money.Zero, wallet.Balance);
        Assert.Contains(topUp.DomainEvents, e => e is TopUpDeclinedDomainEvent declined && declined.ReasonCode == "card-declined");
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
    }

    [Fact]
    public async Task A_contradicting_answer_for_a_finished_top_up_is_ignored()
    {
        var (wallet, topUp) = Pending(5_000);
        await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "ref"), CancellationToken.None);

        var declined = await ResultHandlers().Handle(new DeclineTopUpCommand(topUp.Id, "card-declined"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, declined.Status);
        Assert.Equal(TopUpStatus.Completed, topUp.Status);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    [Fact]
    public async Task An_answer_for_an_unknown_top_up_is_not_found()
    {
        var approved = await ResultHandlers().Handle(new CompleteTopUpCommand(Guid.NewGuid(), 1, "BDT", "ref"), CancellationToken.None);
        var declined = await ResultHandlers().Handle(new DeclineTopUpCommand(Guid.NewGuid(), "card-declined"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, approved.Status);
        Assert.Equal(ResultStatus.NotFound, declined.Status);
    }

    [Fact]
    public async Task An_approval_for_a_pending_top_up_still_credits_a_wallet_suspended_meanwhile()
    {
        var (wallet, topUp) = Pending(5_000);
        wallet.Suspend(WalletAccount.KycPendingReason, _ports.Clock);

        var result = await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "ref"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
        Assert.Equal(WalletStatus.Suspended, wallet.Status);
    }

    [Fact]
    public async Task A_conflicting_save_of_an_approval_is_a_conflict_so_the_consumer_retries()
    {
        var (_, topUp) = Pending(5_000);
        _ports.ConflictOnSave();

        var result = await ResultHandlers().Handle(new CompleteTopUpCommand(topUp.Id, 5_000, "BDT", "ref"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    private (WalletAccount Wallet, TopUp TopUp) Pending(long amount)
    {
        var wallet = _ports.Wallet();
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(amount), _ports.Clock);
        topUp.ClearDomainEvents();
        _ports.TopUps.GetAsync(topUp.Id, Arg.Any<CancellationToken>()).Returns(topUp);
        return (wallet, topUp);
    }
}
