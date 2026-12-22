using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.TopUps.Commands;

/// <summary>
/// Case 3, step 2: the card gateway charged the card (<c>partners.card-charge-approved.v1</c>). One transaction
/// credits the wallet, appends the ledger posting (wallet +, card gateway −), marks the top-up <c>Completed</c> and
/// adds <c>wallet.topped-up.v1</c> to the outbox. The top-up decides (<see cref="TopUp.Complete"/>): a finished one
/// is left as is; an approval for another amount or currency than the top-up's is an error (dead-lettered): the
/// gateway charged something Wallet did not ask for.
/// </summary>
public sealed record CompleteTopUpCommand(Guid TopUpId, long Amount, string Currency, string CardReference) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TopUpId);
}

/// <summary>
/// Case 3: the card gateway declined the charge (<c>partners.card-charge-declined.v1</c>). One transaction marks the
/// top-up <c>Declined</c> with the reason code and adds <c>wallet.top-up-declined.v1</c> to the outbox. Nothing was
/// credited. A finished top-up is left as is (<see cref="TopUp.Decline"/>).
/// </summary>
public sealed record DeclineTopUpCommand(Guid TopUpId, string ReasonCode) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TopUpId);
}

public sealed class CompleteTopUpCommandValidator : AbstractValidator<CompleteTopUpCommand>
{
    public CompleteTopUpCommandValidator() => RuleFor(command => command.TopUpId).NotEmpty();
}

public sealed class DeclineTopUpCommandValidator : AbstractValidator<DeclineTopUpCommand>
{
    public DeclineTopUpCommandValidator() => RuleFor(command => command.TopUpId).NotEmpty();
}

public sealed partial class CardChargeResultHandlers(
    ITopUpRepository topUps,
    IWalletRepository wallets,
    ILedger ledger,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<CardChargeResultHandlers> logger) :
    IRequestHandler<CompleteTopUpCommand, Result<Unit>>,
    IRequestHandler<DeclineTopUpCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(CompleteTopUpCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var topUp = await topUps.GetAsync(request.TopUpId, cancellationToken).ConfigureAwait(false);
        if (topUp is null)
        {
            return Result<Unit>.NotFound($"No top-up found by Id: {request.TopUpId}");
        }

        var wallet = await wallets.GetAsync(topUp.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<Unit>.Error($"The wallet of top-up {topUp.Id} is missing.");
        }

        Money approved;
        try
        {
            approved = Money.Of(request.Amount, request.Currency);
        }
        catch (DomainException) when (topUp.IsFinished)
        {
            // A repeat of an answer already applied: its payload no longer matters (as before), nothing to dead-letter.
            LogUnchanged(logger, topUp.Id, topUp.Status, TransitionOutcome.AlreadyDone);
            return Result<Unit>.Success(Unit.Value);
        }
        catch (DomainException refused)
        {
            return Result<Unit>.Error($"Top-up {topUp.Id}: {refused.Message}");
        }

        Settlement settlement;
        try
        {
            settlement = topUp.Complete(wallet, approved, request.CardReference, clock);
        }
        catch (DomainException refused)
        {
            // The gateway charged something Wallet did not ask for: never credited, dead-lettered for someone to look at.
            return Result<Unit>.Error($"Top-up {topUp.Id}: {refused.Message}");
        }

        if (settlement.Posting is not { } posting)
        {
            LogUnchanged(logger, topUp.Id, topUp.Status, settlement.Outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        ledger.Append(posting);

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The wallet was changed by another request. Retry.");
        }

        LogCompleted(logger, topUp.Id, wallet.Id, topUp.Amount.MinorUnits);
        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<Unit>> Handle(DeclineTopUpCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var topUp = await topUps.GetAsync(request.TopUpId, cancellationToken).ConfigureAwait(false);
        if (topUp is null)
        {
            return Result<Unit>.NotFound($"No top-up found by Id: {request.TopUpId}");
        }

        var outcome = topUp.Decline(request.ReasonCode, clock);
        if (outcome != TransitionOutcome.Applied)
        {
            LogUnchanged(logger, topUp.Id, topUp.Status, outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The top-up was changed by another request. Retry.");
        }

        LogDeclined(logger, topUp.Id, topUp.DeclineReason!);
        return Result<Unit>.Success(Unit.Value);
    }

    // A finished top-up never moves money again (the aggregate decides): the same answer twice (another event id, so
    // the inbox let it through) is logged as such; a contradicting one with a warning, since the gateway answers once
    // per top-up id.
    private static void LogUnchanged(ILogger log, Guid topUpId, TopUpStatus status, TransitionOutcome outcome)
    {
        if (outcome == TransitionOutcome.Contradicted)
        {
            LogContradicting(log, topUpId, status);
        }
        else
        {
            LogAlreadyFinished(log, topUpId, status);
        }
    }

    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ConcurrencyConflictException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} credited {Amount} minor units to wallet {WalletId}")]
    private static partial void LogCompleted(ILogger logger, Guid topUpId, Guid walletId, long amount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} declined by the card gateway ({ReasonCode})")]
    private static partial void LogDeclined(ILogger logger, Guid topUpId, string reasonCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} is already {Status}; the card gateway's answer changes nothing")]
    private static partial void LogAlreadyFinished(ILogger logger, Guid topUpId, TopUpStatus status);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Top-up {TopUpId} is already {Status}; a late, contradicting card gateway answer changes nothing")]
    private static partial void LogContradicting(ILogger logger, Guid topUpId, TopUpStatus status);
}
