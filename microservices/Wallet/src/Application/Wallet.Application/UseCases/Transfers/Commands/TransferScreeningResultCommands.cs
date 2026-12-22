using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Commands;

/// <summary>
/// Case 4, step 3: Screening cleared the transfer (<c>screening.transfer-cleared.v1</c>). One transaction captures the
/// hold, debits the sender, credits the recipient, appends the ledger posting (both wallets, summing to zero), marks
/// the transfer <c>Completed</c> and adds <c>wallet.transfer-completed.v1</c> to the outbox. A finished transfer is
/// left as is (the result arrived twice, or after the other one; <see cref="Transfer.Complete"/> decides).
/// </summary>
public sealed record CompleteTransferCommand(Guid TransferId) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TransferId);
}

/// <summary>
/// Case 5 (compensation): Screening flagged the transfer (<c>screening.transfer-flagged.v1</c>). One transaction
/// releases the hold, marks the transfer <c>Rejected</c> with the reason code and adds
/// <c>wallet.transfer-rejected.v1</c> to the outbox. A finished transfer is left as is.
/// </summary>
public sealed record RejectTransferCommand(Guid TransferId, string ReasonCode) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TransferId);
}

public sealed class CompleteTransferCommandValidator : AbstractValidator<CompleteTransferCommand>
{
    public CompleteTransferCommandValidator() => RuleFor(command => command.TransferId).NotEmpty();
}

public sealed class RejectTransferCommandValidator : AbstractValidator<RejectTransferCommand>
{
    public RejectTransferCommandValidator() => RuleFor(command => command.TransferId).NotEmpty();
}

public sealed partial class TransferScreeningResultHandlers(
    ITransferRepository transfers,
    IWalletRepository wallets,
    ILedger ledger,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<TransferScreeningResultHandlers> logger) :
    IRequestHandler<CompleteTransferCommand, Result<Unit>>,
    IRequestHandler<RejectTransferCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(CompleteTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (transfer is null)
        {
            return Result<Unit>.NotFound($"No transfer found by Id: {request.TransferId}");
        }

        var sender = await wallets.GetAsync(transfer.FromWalletId, cancellationToken).ConfigureAwait(false);
        var recipient = await wallets.GetAsync(transfer.ToWalletId, cancellationToken).ConfigureAwait(false);
        if (sender is null || recipient is null)
        {
            return Result<Unit>.Error($"A wallet of transfer {transfer.Id} is missing.");
        }

        var settlement = transfer.Complete(sender, recipient, clock);
        if (settlement.Posting is not { } posting)
        {
            LogUnchanged(logger, transfer.Id, transfer.Status, settlement.Outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        ledger.Append(posting);

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("A wallet of the transfer was changed by another request. Retry.");
        }

        LogCompleted(logger, transfer.Id);
        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<Unit>> Handle(RejectTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (transfer is null)
        {
            return Result<Unit>.NotFound($"No transfer found by Id: {request.TransferId}");
        }

        var sender = await wallets.GetAsync(transfer.FromWalletId, cancellationToken).ConfigureAwait(false);
        if (sender is null)
        {
            return Result<Unit>.Error($"The sender's wallet of transfer {transfer.Id} is missing.");
        }

        var outcome = transfer.Reject(sender, request.ReasonCode, clock);
        if (outcome != TransitionOutcome.Applied)
        {
            LogUnchanged(logger, transfer.Id, transfer.Status, outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The sender's wallet was changed by another request. Retry.");
        }

        LogRejected(logger, transfer.Id, transfer.RejectionReason!);
        return Result<Unit>.Success(Unit.Value);
    }

    // A finished transfer never moves money again (the aggregate decides): the same result twice (another event id, so
    // the inbox let it through) is logged as such; a contradicting one (cleared after flagged, or the other way round)
    // with a warning, because Screening should answer once per transfer.
    private static void LogUnchanged(ILogger log, Guid transferId, TransferStatus status, TransitionOutcome outcome)
    {
        if (outcome == TransitionOutcome.Contradicted)
        {
            LogContradicting(log, transferId, status);
        }
        else
        {
            LogAlreadyFinished(log, transferId, status);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} completed: both wallets posted")]
    private static partial void LogCompleted(ILogger logger, Guid transferId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} rejected ({ReasonCode}): hold released")]
    private static partial void LogRejected(ILogger logger, Guid transferId, string reasonCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} is already {Status}; the screening result changes nothing")]
    private static partial void LogAlreadyFinished(ILogger logger, Guid transferId, TransferStatus status);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Transfer {TransferId} is already {Status}; a late, contradicting screening result changes nothing")]
    private static partial void LogContradicting(ILogger logger, Guid transferId, TransferStatus status);
}
