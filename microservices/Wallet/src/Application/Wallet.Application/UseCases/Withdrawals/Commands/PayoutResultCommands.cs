using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.Commands;

/// <summary>
/// Case 6: the bank paid out (<c>payout.succeeded.v1</c>). One transaction captures the hold, appends the ledger posting
/// (wallet −, bank +), marks the withdrawal <c>Completed</c> and adds <c>wallet.withdrawal-completed.v1</c> to the
/// outbox. A finished withdrawal is left as is.
/// </summary>
public sealed record CompleteWithdrawalCommand(Guid WithdrawalId) : IRequest<Result<Unit>>;

/// <summary>
/// Case 6 (compensation): the payout failed (<c>payout.failed.v1</c>). One transaction releases the hold, marks the
/// withdrawal <c>Failed</c> with the reason code and adds <c>wallet.withdrawal-failed.v1</c> to the outbox. A finished
/// withdrawal is left as is.
/// </summary>
public sealed record FailWithdrawalCommand(Guid WithdrawalId, string ReasonCode) : IRequest<Result<Unit>>;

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
        return ApplyAsync(request.WithdrawalId, WithdrawalStatus.Completed, (withdrawal, wallet) =>
        {
            ledger.Append(withdrawal.Complete(wallet, clock));
            LogCompleted(logger, withdrawal.Id);
        }, cancellationToken);
    }

    public Task<Result<Unit>> Handle(FailWithdrawalCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApplyAsync(request.WithdrawalId, WithdrawalStatus.Failed, (withdrawal, wallet) =>
        {
            withdrawal.Fail(wallet, request.ReasonCode, clock);
            LogFailed(logger, withdrawal.Id, withdrawal.FailureReason!);
        }, cancellationToken);
    }

    private async Task<Result<Unit>> ApplyAsync(
        Guid withdrawalId, WithdrawalStatus outcome, Action<Withdrawal, WalletAccount> change, CancellationToken cancellationToken)
    {
        var withdrawal = await withdrawals.GetAsync(withdrawalId, cancellationToken).ConfigureAwait(false);
        if (withdrawal is null)
        {
            return Result<Unit>.NotFound($"No withdrawal found by Id: {withdrawalId}");
        }

        if (withdrawal.IsFinished)
        {
            // Never settled twice: the same result again is a no-op; a contradicting one (failed after succeeded, or
            // the other way round) too, with a warning, since Payout answers once per withdrawal.
            if (withdrawal.Status == outcome)
            {
                LogAlreadyFinished(logger, withdrawal.Id, withdrawal.Status);
            }
            else
            {
                LogContradicting(logger, withdrawal.Id, withdrawal.Status, outcome);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        var wallet = await wallets.GetAsync(withdrawal.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<Unit>.Error($"The wallet of withdrawal {withdrawal.Id} is missing.");
        }

        change(withdrawal, wallet);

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
        Message = "Withdrawal {WithdrawalId} is already {Status}; a late payout result asking for {Outcome} is ignored")]
    private static partial void LogContradicting(ILogger logger, Guid withdrawalId, WithdrawalStatus status, WithdrawalStatus outcome);
}
