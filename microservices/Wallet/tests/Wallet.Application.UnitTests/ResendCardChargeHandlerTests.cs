using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Sagas;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>A pending top-up the card gateway has not answered within <c>Sagas:TopUpResendAfter</c> is asked for again.</summary>
public class ResendCardChargeHandlerTests
{
    private readonly Ports _ports = new();
    private readonly SagaOptions _options = new() { TopUpResendAfter = TimeSpan.FromMinutes(5), TopUpMaxResends = 2 };

    private ResendCardChargeCommandHandler Handler(TimeProvider clock) => new(
        _ports.TopUps, _ports.UnitOfWork, clock,
        Microsoft.Extensions.Options.Options.Create(_options), Ports.Log<ResendCardChargeCommandHandler>());

    private FixedTimeProvider Later(int minutes) => new(_ports.Clock.GetUtcNow().AddMinutes(minutes));

    [Fact]
    public async Task A_top_up_without_an_answer_is_asked_for_again_in_one_save_and_stays_pending()
    {
        var topUp = Pending();

        var result = await Handler(Later(6)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(ChargeResendOutcome.Sent, result.Value);
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(1, topUp.ChargeResends);
        Assert.Contains(topUp.DomainEvents, e => e is TopUpChargeRequestedAgainDomainEvent again && again.Amount == 5_000);
        await _ports.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_top_up_asked_for_recently_is_left_as_is()
    {
        var topUp = Pending();

        var result = await Handler(Later(4)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);

        Assert.Equal(ChargeResendOutcome.NotDue, result.Value);
        Assert.Empty(topUp.DomainEvents);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task After_the_last_allowed_repeat_the_top_up_stays_pending_and_nothing_is_sent()
    {
        var topUp = Pending();
        await Handler(Later(6)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);
        await Handler(Later(12)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);
        _ports.UnitOfWork.ClearReceivedCalls();

        var result = await Handler(Later(18)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);

        Assert.Equal(ChargeResendOutcome.LimitReached, result.Value);
        Assert.Equal(TopUpStatus.Pending, topUp.Status);
        Assert.Equal(2, topUp.ChargeResends);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_top_up_answered_meanwhile_is_left_as_is()
    {
        var topUp = Pending();
        topUp.Decline("card-declined", _ports.Clock);

        var result = await Handler(Later(6)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);

        Assert.Equal(ChargeResendOutcome.Finished, result.Value);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_conflict_with_the_gateways_answer_is_reported_so_the_next_sweep_looks_again()
    {
        var topUp = Pending();
        _ports.ConflictOnSave();

        var result = await Handler(Later(6)).Handle(new ResendCardChargeCommand(topUp.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task An_unknown_top_up_is_not_found()
    {
        var result = await Handler(_ports.Clock).Handle(new ResendCardChargeCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    private TopUp Pending()
    {
        var wallet = _ports.Wallet();
        var topUp = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(5_000), _ports.Clock);
        topUp.ClearDomainEvents();
        _ports.TopUps.GetAsync(topUp.Id, Arg.Any<CancellationToken>()).Returns(topUp);
        return topUp;
    }
}
