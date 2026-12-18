using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.TopUps.Commands;

/// <summary>
/// Case 3, step 2: the card gateway charged the card (<c>partners.card-charge-approved.v1</c>). One transaction
/// credits the wallet, appends the ledger posting (wallet +, card gateway −), marks the top-up <c>Completed</c> and
/// adds <c>wallet.topped-up.v1</c> to the outbox. A finished top-up is left as is. An approval for another amount or
/// currency than the top-up's is an error (dead-lettered): the gateway charged something Wallet did not ask for.
/// </summary>
public sealed record CompleteTopUpCommand(Guid TopUpId, long Amount, string Currency, string CardReference) : IRequest<Result<Unit>>;

/// <summary>
/// Case 3: the card gateway declined the charge (<c>partners.card-charge-declined.v1</c>). One transaction marks the
/// top-up <c>Declined</c> with the reason code and adds <c>wallet.top-up-declined.v1</c> to the outbox. Nothing was
/// credited. A finished top-up is left as is.
/// </summary>
public sealed record DeclineTopUpCommand(Guid TopUpId, string ReasonCode) : IRequest<Result<Unit>>;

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

        if (topUp.IsFinished)
        {
            Ignore(topUp, TopUpStatus.Completed);
            return Result<Unit>.Success(Unit.Value);
        }

        if (request.Amount != topUp.Amount.MinorUnits
            || !string.Equals(request.Currency, topUp.Amount.Currency, StringComparison.Ordinal))
        {
            return Result<Unit>.Error(
                $"The card gateway approved top-up {topUp.Id} for another amount or currency than requested.");
        }

        var wallet = await wallets.GetAsync(topUp.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<Unit>.Error($"The wallet of top-up {topUp.Id} is missing.");
        }

        ledger.Append(topUp.Complete(wallet, request.CardReference, clock));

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

        if (topUp.IsFinished)
        {
            Ignore(topUp, TopUpStatus.Declined);
            return Result<Unit>.Success(Unit.Value);
        }

        topUp.Decline(request.ReasonCode, clock);

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The top-up was changed by another request. Retry.");
        }

        LogDeclined(logger, topUp.Id, topUp.DeclineReason!);
        return Result<Unit>.Success(Unit.Value);
    }

    // A finished top-up never moves money again: the same answer twice (another event id, so the inbox let it through)
    // is a no-op; a contradicting one is a no-op too, with a warning, since the gateway answers once per top-up id.
    private void Ignore(TopUp topUp, TopUpStatus outcome)
    {
        if (topUp.Status == outcome)
        {
            LogAlreadyFinished(logger, topUp.Id, topUp.Status);
        }
        else
        {
            LogContradicting(logger, topUp.Id, topUp.Status, outcome);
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
        Message = "Top-up {TopUpId} is already {Status}; a late card gateway answer asking for {Outcome} is ignored")]
    private static partial void LogContradicting(ILogger logger, Guid topUpId, TopUpStatus status, TopUpStatus outcome);
}
