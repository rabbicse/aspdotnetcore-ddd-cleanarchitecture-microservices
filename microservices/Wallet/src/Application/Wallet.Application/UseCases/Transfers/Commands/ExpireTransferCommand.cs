using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Commands;

/// <summary>
/// Cases 4-5, timeout: Screening has not answered within <see cref="SagaOptions.TransferTimeout"/>. One transaction
/// releases the hold, marks the transfer <c>Rejected</c> with <see cref="Transfer.ScreeningTimeoutReason"/> and adds
/// <c>wallet.transfer-rejected.v1</c> to the outbox. A transfer that finished meanwhile, or is not old enough (the
/// sweeper's list was stale), is left as is: <see cref="Transfer.Expire"/> decides. A screening result that arrives later is ignored, as for any finished
/// transfer. Racing a screening result, <c>wallets.version</c> lets only one of them commit; the loser retries and
/// finds the transfer finished.
/// </summary>
public sealed record ExpireTransferCommand(Guid TransferId) : IRequest<Result<Unit>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TransferId);
}

public sealed class ExpireTransferCommandValidator : AbstractValidator<ExpireTransferCommand>
{
    public ExpireTransferCommandValidator() => RuleFor(command => command.TransferId).NotEmpty();
}

public sealed partial class ExpireTransferCommandHandler(
    ITransferRepository transfers,
    IWalletRepository wallets,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    IOptions<SagaOptions> options,
    ILogger<ExpireTransferCommandHandler> logger) : IRequestHandler<ExpireTransferCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(ExpireTransferCommand request, CancellationToken cancellationToken)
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

        // The transfer decides whether it timed out; one that is not due, or finished meanwhile, changes nothing.
        if (transfer.Expire(sender, options.Value.TransferTimeout, clock) != TransitionOutcome.Applied)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<Unit>.Conflict("The sender's wallet was changed by another request. Retry.");
        }

        LogExpired(logger, transfer.Id, options.Value.TransferTimeout);
        return Result<Unit>.Success(Unit.Value);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Transfer {TransferId} rejected: Screening did not answer within {Timeout}; hold released")]
    private static partial void LogExpired(ILogger logger, Guid transferId, TimeSpan timeout);
}
