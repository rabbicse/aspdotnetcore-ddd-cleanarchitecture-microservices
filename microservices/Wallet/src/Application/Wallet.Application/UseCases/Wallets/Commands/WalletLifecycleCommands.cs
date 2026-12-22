using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.Commands;

/// <summary>
/// KYC no longer vouches for the customer (<c>kyc.customer-updated.v1</c>: Pending again, reason
/// <see cref="WalletAccount.KycPendingReason"/>; <c>kyc.customer-rejected.v1</c>: <see cref="WalletAccount.KycRejectedReason"/>).
/// One transaction suspends the customer's wallet: no new top-up, transfer out, withdrawal or transfer in until the
/// next <c>kyc.customer-verified.v1</c> reactivates it; sagas already in flight finish normally. A customer without a
/// wallet (never verified), a wallet already suspended for that reason, or a closed one, is left as is.
/// </summary>
/// <param name="OccurredOn">When KYC's fact happened (the event's occurred-on): an older fact than the wallet follows
/// changes nothing.</param>
public sealed record SuspendWalletCommand(Guid CustomerId, string ReasonCode, DateTime? OccurredOn = null) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(CustomerId);
}

/// <summary>
/// KYC deleted the customer (<c>kyc.customer-deleted.v1</c>). One transaction closes the customer's wallet for good;
/// its balance and ledger stay, and holds already placed are still settled by their sagas. A customer without a wallet,
/// or a wallet already closed, is left as is.
/// </summary>
public sealed record CloseWalletCommand(Guid CustomerId, DateTime? OccurredOn = null) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(CustomerId);
}

public sealed class SuspendWalletCommandValidator : AbstractValidator<SuspendWalletCommand>
{
    public SuspendWalletCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.ReasonCode).NotEmpty().MaximumLength(WalletAccount.MaxStatusReasonLength);
    }
}

public sealed class CloseWalletCommandValidator : AbstractValidator<CloseWalletCommand>
{
    public CloseWalletCommandValidator() => RuleFor(command => command.CustomerId).NotEmpty();
}

public sealed partial class WalletLifecycleHandlers(
    IWalletRepository wallets,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<WalletLifecycleHandlers> logger) :
    IRequestHandler<SuspendWalletCommand, Result<Unit>>,
    IRequestHandler<CloseWalletCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(SuspendWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApplyAsync(request.CustomerId, wallet => wallet.Suspend(request.ReasonCode, clock, request.OccurredOn), cancellationToken);
    }

    public Task<Result<Unit>> Handle(CloseWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ApplyAsync(request.CustomerId, wallet => wallet.Close(clock, request.OccurredOn), cancellationToken);
    }

    private async Task<Result<Unit>> ApplyAsync(
        Guid customerId, Func<WalletAccount, TransitionOutcome> transition, CancellationToken cancellationToken)
    {
        var wallet = await wallets.GetByCustomerIdAsync(customerId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            // KYC tells every customer's story; only verified customers have a wallet to change.
            LogNoWallet(logger, customerId);
            return Result<Unit>.Success(Unit.Value);
        }

        var loadedVersion = wallet.Version;
        TransitionOutcome outcome;
        try
        {
            outcome = transition(wallet);
        }
        catch (DomainException refused)
        {
            return Result<Unit>.Conflict(refused.Message);
        }

        // Saved when the wallet changed: a new status, or a repeat confirmed by a newer fact (StatusAsOf moved on).
        if (wallet.Version != loadedVersion)
        {
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException)
            {
                return Result<Unit>.Conflict("The wallet was changed by another request. Retry.");
            }
        }

        if (outcome != TransitionOutcome.Applied)
        {
            LogUnchanged(logger, wallet.Id, wallet.Status, outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        LogChanged(logger, wallet.Id, customerId, wallet.Status, wallet.StatusReason);
        return Result<Unit>.Success(Unit.Value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Wallet {WalletId} of customer {CustomerId} is now {Status} ({Reason})")]
    private static partial void LogChanged(ILogger logger, Guid walletId, Guid customerId, WalletStatus status, string? reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Customer {CustomerId} has no wallet; the KYC change needs none")]
    private static partial void LogNoWallet(ILogger logger, Guid customerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wallet {WalletId} is {Status}; the KYC change changes nothing ({Outcome})")]
    private static partial void LogUnchanged(ILogger logger, Guid walletId, WalletStatus status, TransitionOutcome outcome);
}
