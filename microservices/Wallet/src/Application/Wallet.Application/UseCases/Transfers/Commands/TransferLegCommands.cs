using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Commands;

// The two legs of a transfer that settles across shards (docs/design/11-postgres-sharding-plan.md, section 4). Each is
// one local transaction on one shard, behind the inbox; the aggregates make every step idempotent.

/// <summary>
/// The credit leg, on the recipient's shard (<c>wallet.transfer-credit-requested.v1</c>). One transaction credits the
/// recipient from the shard's clearing account, appends the posting (clearing −, recipient +), writes the transfer's
/// receipt and adds <c>wallet.transfer-credited.v1</c> to the outbox; a wallet that cannot receive it (suspended,
/// closed, not here) gets nothing and <c>wallet.transfer-credit-refused.v1</c> answers instead. A request for a
/// transfer that already has a receipt is answered again and credits nothing (<see cref="TransferReceipt.AnswerAgain"/>).
/// </summary>
public sealed record CreditTransferCommand(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>The recipient's shard.</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(RecipientCustomerId);
}

/// <summary>
/// The credit leg's answer, on the sender's shard (<c>wallet.transfer-credited.v1</c>): the settling transfer is
/// <c>Completed</c> and <c>wallet.transfer-completed.v1</c> goes out as for one transaction.
/// </summary>
public sealed record ConfirmTransferCreditCommand(Guid TransferId, Guid SenderCustomerId) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>The sender's shard.</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(SenderCustomerId);
}

/// <summary>
/// The credit leg's refusal, on the sender's shard (<c>wallet.transfer-credit-refused.v1</c>): one transaction refunds
/// the sender from the clearing account (posting clearing −, sender +), rejects the transfer with the reason and adds
/// <c>wallet.transfer-rejected.v1</c> to the outbox.
/// </summary>
public sealed record RefuseTransferCreditCommand(Guid TransferId, Guid SenderCustomerId, string ReasonCode)
    : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>The sender's shard.</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(SenderCustomerId);
}

/// <summary>
/// Wallet.Worker's settlement sweep: a settling transfer whose credit leg has not answered within
/// <see cref="SagaOptions.TransferCreditResendAfter"/> asks for it again (<see cref="Transfer.RequestCreditAgain"/>).
/// </summary>
public sealed record ResendTransferCreditCommand(Guid TransferId) : IRequest<Result<TransitionOutcome>>, IShardRouted
{
    /// <summary>The transfer's (the sender's) shard.</summary>
    public ShardKey ShardKey => ShardKey.ForId(TransferId);
}

public sealed class CreditTransferCommandValidator : AbstractValidator<CreditTransferCommand>
{
    public CreditTransferCommandValidator()
    {
        RuleFor(command => command.TransferId).NotEmpty();
        RuleFor(command => command.SenderWalletId).NotEmpty();
        RuleFor(command => command.SenderCustomerId).NotEmpty();
        RuleFor(command => command.RecipientWalletId).NotEmpty();
        RuleFor(command => command.RecipientCustomerId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.Currency).Equal(Money.Bdt);
    }
}

public sealed class ConfirmTransferCreditCommandValidator : AbstractValidator<ConfirmTransferCreditCommand>
{
    public ConfirmTransferCreditCommandValidator()
    {
        RuleFor(command => command.TransferId).NotEmpty();
        RuleFor(command => command.SenderCustomerId).NotEmpty();
    }
}

public sealed class RefuseTransferCreditCommandValidator : AbstractValidator<RefuseTransferCreditCommand>
{
    public RefuseTransferCreditCommandValidator()
    {
        RuleFor(command => command.TransferId).NotEmpty();
        RuleFor(command => command.SenderCustomerId).NotEmpty();
    }
}

public sealed class ResendTransferCreditCommandValidator : AbstractValidator<ResendTransferCreditCommand>
{
    public ResendTransferCreditCommandValidator() => RuleFor(command => command.TransferId).NotEmpty();
}

public sealed partial class TransferLegHandlers(
    ITransferRepository transfers,
    ITransferReceiptRepository receipts,
    IWalletRepository wallets,
    ILedger ledger,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    IOptions<SagaOptions> sagas,
    ILogger<TransferLegHandlers> logger) :
    IRequestHandler<CreditTransferCommand, Result<Unit>>,
    IRequestHandler<ConfirmTransferCreditCommand, Result<Unit>>,
    IRequestHandler<RefuseTransferCreditCommand, Result<Unit>>,
    IRequestHandler<ResendTransferCreditCommand, Result<TransitionOutcome>>
{
    public async Task<Result<Unit>> Handle(CreditTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The receipt is the credit leg's decision: a request that comes again is answered again, never credited twice.
        var receipt = await receipts.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (receipt is not null)
        {
            if (receipt.AnswerAgain(clock) == TransitionOutcome.Applied
                && !await TrySaveAsync(cancellationToken).ConfigureAwait(false))
            {
                return Result<Unit>.Conflict("The transfer's receipt was written by another request. Retry.");
            }

            LogAnsweredAgain(logger, request.TransferId, receipt.Status);
            return Result<Unit>.Success(Unit.Value);
        }

        var recipient = await wallets.GetAsync(request.RecipientWalletId, cancellationToken).ConfigureAwait(false);
        var credit = new TransferCreditRequest(
            request.TransferId, request.SenderWalletId, request.SenderCustomerId, request.RecipientWalletId,
            request.RecipientCustomerId, Money.Of(request.Amount, request.Currency));
        var (decided, posting) = TransferReceipt.Credit(credit, recipient, clock);
        receipts.Add(decided);
        if (posting is not null)
        {
            ledger.Append(posting);
        }

        // A conflict: the recipient's wallet changed meanwhile, or the same request is being credited by another
        // delivery (the receipt's key). The retry finds the receipt, or credits on the new version.
        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The recipient's wallet or the transfer's receipt was changed by another request. Retry.");
        }

        LogCreditLeg(logger, request.TransferId, decided.Status);
        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<Unit>> Handle(ConfirmTransferCreditCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (transfer is null)
        {
            return Result<Unit>.NotFound($"No transfer found by Id: {request.TransferId}");
        }

        var outcome = transfer.ConfirmCredit(clock);
        if (outcome != TransitionOutcome.Applied)
        {
            LogAnswerChangesNothing(logger, transfer.Id, transfer.Status, outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The transfer was changed by another request. Retry.");
        }

        LogCompleted(logger, transfer.Id);
        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<Unit>> Handle(RefuseTransferCreditCommand request, CancellationToken cancellationToken)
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

        var refund = transfer.Refund(sender, request.ReasonCode, clock);
        if (refund.Outcome != TransitionOutcome.Applied)
        {
            LogAnswerChangesNothing(logger, transfer.Id, transfer.Status, refund.Outcome);
            return Result<Unit>.Success(Unit.Value);
        }

        ledger.Append(refund.Posting!);
        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Unit>.Conflict("The sender's wallet was changed by another request. Retry.");
        }

        LogRefunded(logger, transfer.Id, transfer.RejectionReason!);
        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<TransitionOutcome>> Handle(ResendTransferCreditCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (transfer is null)
        {
            return Result<TransitionOutcome>.NotFound($"No transfer found by Id: {request.TransferId}");
        }

        var options = sagas.Value;
        var cutoff = clock.GetUtcNow().UtcDateTime - options.TransferCreditResendAfter;
        var outcome = transfer.RequestCreditAgain(cutoff, options.TransferCreditMaxResends, clock);
        if (outcome != TransitionOutcome.Applied)
        {
            return Result<TransitionOutcome>.Success(outcome);
        }

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<TransitionOutcome>.Conflict("The transfer was changed by another request. Retry.");
        }

        LogCreditAskedAgain(logger, transfer.Id, transfer.CreditResends, options.TransferCreditMaxResends);
        return Result<TransitionOutcome>.Success(outcome);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId}: credit leg {Status} on the recipient's shard")]
    private static partial void LogCreditLeg(ILogger logger, Guid transferId, TransferReceiptStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId}: credit asked for again, already {Status}; answered again")]
    private static partial void LogAnsweredAgain(ILogger logger, Guid transferId, TransferReceiptStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} completed: the recipient's shard credited it")]
    private static partial void LogCompleted(ILogger logger, Guid transferId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Transfer {TransferId} rejected ({ReasonCode}) after its debit leg: the sender was refunded")]
    private static partial void LogRefunded(ILogger logger, Guid transferId, string reasonCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} is {Status}; the credit leg's answer changes nothing ({Outcome})")]
    private static partial void LogAnswerChangesNothing(ILogger logger, Guid transferId, TransferStatus status, TransitionOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Transfer {TransferId} still settling: its credit was asked for again ({Resends} of {MaxResends})")]
    private static partial void LogCreditAskedAgain(ILogger logger, Guid transferId, int resends, int maxResends);
}
