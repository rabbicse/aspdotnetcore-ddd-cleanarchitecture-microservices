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
        _ports.Caller, _ports.Options, Ports.Log<TopUpWalletCommandHandler>());

    [Fact]
    public async Task A_top_up_commits_the_key_in_flight_charges_the_card_then_credits_and_completes_the_key()
    {
        var wallet = _ports.Wallet();
        var saves = 0;
        IdempotencyRecord? inFlightAtCharge = null;
        _ports.UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            saves++;
            _ports.Idempotency.Commit();
            return true;
        });
        _ports.CardGateway.ChargeAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                inFlightAtCharge = _ports.Idempotency.Saved.Values.Single();
                Assert.False(inFlightAtCharge.IsCompleted); // committed before the charge
                Assert.Equal(1, saves);
                return new CardCharge(true, "ref");
            });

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
        var stored = Assert.Single(_ports.Idempotency.Saved.Values);
        Assert.Same(inFlightAtCharge, stored);
        Assert.Equal($"top-up:{wallet.Id}:key-1", stored.Key);
        Assert.Equal(201, stored.StatusCode);
        Assert.Equal(body.TopUpId, stored.ResourceId);
        Assert.Null(stored.LockedUntil);
        Assert.Equal(_ports.Clock.GetUtcNow().UtcDateTime.AddHours(24), stored.ExpiresOn);
        Assert.Equal(2, saves);
    }

    [Fact]
    public async Task The_same_key_and_request_replay_the_first_response_and_change_nothing()
    {
        var wallet = _ports.Wallet();
        var first = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);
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

        var result = await Handler().Handle(new TopUpWalletCommand(second.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(Money.Of(5_000), second.Balance);
    }

    [Fact]
    public async Task A_retry_while_the_first_request_is_in_flight_is_in_progress_and_charges_nothing()
    {
        var wallet = _ports.Wallet();
        var running = Stored(wallet.Id, 5_000, "key-1", Guid.NewGuid(), startedAgo: TimeSpan.FromSeconds(5));

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.InProgress, result.Value.Outcome);
        Assert.False(running.IsCompleted);
        Assert.Equal(Money.Zero, wallet.Balance);
        await _ports.CardGateway.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default!, default);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_retry_after_the_lease_ran_out_resumes_with_the_same_top_up_id()
    {
        var wallet = _ports.Wallet();
        var topUpId = Guid.NewGuid();
        var abandoned = Stored(wallet.Id, 5_000, "key-1", topUpId, startedAgo: TimeSpan.FromMinutes(2));

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(topUpId, result.Value.Body!.TopUpId);
        await _ports.CardGateway.Received(1).ChargeAsync(topUpId, 5_000, "BDT", Arg.Any<CancellationToken>());
        Assert.True(abandoned.IsCompleted);
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    [Fact]
    public async Task A_credit_that_fails_to_commit_after_the_charge_frees_the_lease_and_the_retry_charges_the_same_top_up_id()
    {
        var wallet = _ports.Wallet();
        var saves = 0;
        _ports.UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++saves == 2)
            {
                throw new ConcurrencyConflictException("the wallet changed");
            }

            _ports.Idempotency.Commit();
            return true;
        });

        var failed = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, failed.Status);
        var record = _ports.Idempotency.Saved.Values.Single();
        var (releasedKey, _) = Assert.Single(_ports.Idempotency.Released);
        Assert.Equal(record.Key, releasedKey);

        // The release ends the lease in the database; the retry runs in a new scope with a freshly loaded wallet.
        _ports.Idempotency.Saved[record.Key] = Stored(wallet.Id, 5_000, "key-1", record.ResourceId!.Value, startedAgo: TimeSpan.FromMinutes(1));
        _ports.SaveSucceeds();
        var fresh = _ports.Wallet();
        _ports.Wallets.GetAsync(wallet.Id, Arg.Any<CancellationToken>()).Returns(fresh);

        var retried = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, retried.Status);
        var charged = _ports.CardGateway.ReceivedCalls().Select(call => (Guid)call.GetArguments()[0]!).ToList();
        Assert.Equal(2, charged.Count);
        Assert.Equal(charged[0], charged[1]);
        Assert.Equal(charged[0], retried.Value.Body!.TopUpId);
        Assert.Equal(Money.Of(5_000), fresh.Balance);
    }

    [Fact]
    public async Task An_expired_key_answers_nothing_and_is_reused_for_a_new_top_up()
    {
        var wallet = _ports.Wallet();
        var old = IdempotencyRecord.Completed(
            $"top-up:{wallet.Id}:key-1", "another-request", Guid.NewGuid(), 201, "{}",
            _ports.Clock.GetUtcNow().UtcDateTime.AddDays(-2), TimeSpan.FromHours(24));
        _ports.Idempotency.Saved[old.Key] = old;

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Same(old, Assert.Single(_ports.Idempotency.Saved.Values)); // the row is reused, not added
        Assert.Empty(_ports.Idempotency.Added);
        Assert.Equal(result.Value.Body!.TopUpId, old.ResourceId);
        Assert.Equal(201, old.StatusCode);
        Assert.False(old.IsExpired(_ports.Clock.GetUtcNow().UtcDateTime));
        Assert.Equal(Money.Of(5_000), wallet.Balance);
    }

    [Fact]
    public async Task A_key_lifetime_from_the_options_sets_the_expiry()
    {
        _ports.IdempotencySettings.KeyLifetime = TimeSpan.FromHours(2);
        var wallet = _ports.Wallet();

        await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(_ports.Clock.GetUtcNow().UtcDateTime.AddHours(2), _ports.Idempotency.Saved.Values.Single().ExpiresOn);
    }

    [Fact]
    public async Task An_unknown_wallet_is_not_found()
    {
        var result = await Handler().Handle(new TopUpWalletCommand(Guid.NewGuid(), 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Empty(_ports.Idempotency.Added);
    }

    [Fact]
    public async Task A_declined_card_credits_nothing_and_frees_the_key()
    {
        var wallet = _ports.Wallet();
        _ports.CardGateway.ChargeAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new CardCharge(false, "ref", "insufficient-funds"));

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(Money.Zero, wallet.Balance);
        Assert.Empty(_ports.Idempotency.Saved);
        _ports.Ledger.DidNotReceiveWithAnyArgs().Append(default!);
    }

    [Fact]
    public async Task A_racing_request_with_the_same_key_is_a_conflict_before_any_charge()
    {
        var wallet = _ports.Wallet();
        _ports.ConflictOnSave();

        var result = await Handler().Handle(new TopUpWalletCommand(wallet.Id, 5_000, "key-1"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        await _ports.CardGateway.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default!, default);
    }

    /// <summary>A saved in-flight record for this top-up, started <paramref name="startedAgo"/> (lease 30 s).</summary>
    private IdempotencyRecord Stored(Guid walletId, long amount, string key, Guid topUpId, TimeSpan startedAgo)
    {
        var record = IdempotencyRecord.InFlight(
            IdempotencyKeys.Scope(TopUpWalletCommand.Operation, walletId, key),
            IdempotencyKeys.Hash(new { WalletId = walletId, Amount = amount }),
            topUpId,
            _ports.Clock.GetUtcNow().UtcDateTime - startedAgo,
            TimeSpan.FromHours(24),
            TimeSpan.FromSeconds(30));
        _ports.Idempotency.Saved[record.Key] = record;
        return record;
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
