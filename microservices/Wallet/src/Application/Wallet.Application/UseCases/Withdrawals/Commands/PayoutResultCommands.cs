using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.Commands;

/// <summary>
/// Case 6: the bank paid out (<c>payout.succeeded.v1</c>). One transaction captures the hold, appends the ledger posting
/// (wallet −, bank +), marks the withdrawal <c>Completed</c> and adds <c>wallet.withdrawal-completed.v1</c> to the
/// outbox. A finished withdrawal is left as is (<see cref="Withdrawal.Complete"/> decides).
/// </summary>
public sealed record CompleteWithdrawalCommand(Guid WithdrawalId) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WithdrawalId);
}

/// <summary>
/// Case 6 (compensation): the payout failed (<c>payout.failed.v1</c>). One transaction releases the hold, marks the
/// withdrawal <c>Failed</c> with the reason code and adds <c>wallet.withdrawal-failed.v1</c> to the outbox. A finished
/// withdrawal is left as is (<see cref="Withdrawal.Fail"/> decides).
/// </summary>
public sealed record FailWithdrawalCommand(Guid WithdrawalId, string ReasonCode) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WithdrawalId);
}

public sealed class CompleteWithdrawalCommandValidator : AbstractValidator<CompleteWithdrawalCommand>
{
    public CompleteWithdrawalCommandValidator() => RuleFor(command => command.WithdrawalId).NotEmpty();
}

public sealed class FailWithdrawalCommandValidator : AbstractValidator<FailWithdrawalCommand>
{
    public FailWithdrawalCommandValidator() => RuleFor(command => command.WithdrawalId).NotEmpty();
}

public sealed partial class PayoutResultHandlers(
    IWithdrawalRepository withdrawals,
    IWalletRepository wallets,
    ILedger ledger,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<PayoutResultHandlers> logger) :
    IRequestHandler<CompleteWithdrawalCommand, Result<Unit>>,
    IRequestHandler<FailWithdrawalCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(CompleteWithdrawalCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApplyAsync(request.WithdrawalId, (withdrawal, wallet) =>
        {
            var settlement = withdrawal.Complete(wallet, clock);
            if (settlement.Posting is { } posting)
            {
                ledger.Append(posting);
                LogCompleted(logger, withdrawal.Id);
            }

            return settlement.Outcome;
        }, cancellationToken);
    }

    public Task<Result<Unit>> Handle(FailWithdrawalCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApplyAsync(request.WithdrawalId, (withdrawal, wallet) =>
        {
            var outcome = withdrawal.Fail(wallet, request.ReasonCode, clock);
            if (outcome == TransitionOutcome.Applied)
            {
                LogFailed(logger, withdrawal.Id, withdrawal.FailureReason!);
            }

            return outcome;
        }, cancellationToken);
    }

    private async Task<Result<Unit>> ApplyAsync(
        Guid withdrawalId, Func<Withdrawal, WalletAccount, TransitionOutcome> change, CancellationToken cancellationToken)
    {
        var withdrawal = await withdrawals.GetAsync(withdrawalId, cancellationToken).ConfigureAwait(false);
        if (withdrawal is null)
        {
            return Result<Unit>.NotFound($"No withdrawal found by Id: {withdrawalId}");
        }

        var wallet = await wallets.GetAsync(withdrawal.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<Unit>.Error($"The wallet of withdrawal {withdrawal.Id} is missing.");
        }

        var outcome = change(withdrawal, wallet);
        if (outcome != TransitionOutcome.Applied)
        {
            // Never settled twice (the withdrawal decides): the same result again is logged as such; a contradicting
            // one (failed after succeeded, or the other way round) with a warning, since Payout answers once.
            if (outcome == TransitionOutcome.Contradicted)
            {
                LogContradicting(logger, withdrawal.Id, withdrawal.Status);
            }
            else
            {
                LogAlreadyFinished(logger, withdrawal.Id, withdrawal.Status);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<Unit>.Conflict("The wallet was changed by another request. Retry.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Withdrawal {WithdrawalId} completed: hold captured")]
    private static partial void LogCompleted(ILogger logger, Guid withdrawalId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Withdrawal {WithdrawalId} failed ({ReasonCode}): hold released")]
    private static partial void LogFailed(ILogger logger, Guid withdrawalId, string reasonCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Withdrawal {WithdrawalId} is already {Status}; the payout result changes nothing")]
    private static partial void LogAlreadyFinished(ILogger logger, Guid withdrawalId, WithdrawalStatus status);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Withdrawal {WithdrawalId} is already {Status}; a late, contradicting payout result changes nothing")]
    private static partial void LogContradicting(ILogger logger, Guid withdrawalId, WithdrawalStatus status);
}
