using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Idempotency;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Commands;

/// <summary>
/// Case 4, step 1: starts a P2P transfer. One transaction places a hold on the sender's wallet, stores the
/// <see cref="Transfer"/> in <c>Screening</c>, stores the idempotency record and adds
/// <c>wallet.transfer-screening-requested.v1</c> (topic <c>screening.requests</c>) to the outbox. Not enough available
/// balance is a conflict and nothing is stored. Only the sender wallet's owner (or a <c>wallet:operate</c> operator)
/// may send from it (403); the recipient can be anyone's wallet.
/// </summary>
public sealed record RequestTransferCommand(Guid FromWalletId, Guid ToWalletId, long Amount, string IdempotencyKey)
    : IRequest<Result<IdempotentResponse<TransferAcceptedResponse>>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(FromWalletId);

    /// <summary>The scope of a transfer's idempotency key (with the sender's wallet).</summary>
    public const string Operation = "transfer";
}

public sealed class RequestTransferCommandValidator : AbstractValidator<RequestTransferCommand>
{
    public RequestTransferCommandValidator()
    {
        RuleFor(command => command.FromWalletId).NotEmpty();
        RuleFor(command => command.ToWalletId).NotEmpty()
            .NotEqual(command => command.FromWalletId).WithMessage("A transfer needs two different wallets.");
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.IdempotencyKey).NotEmpty().MaximumLength(IdempotencyKeys.MaxLength);
    }
}

public sealed partial class RequestTransferCommandHandler(
    IWalletRepository wallets,
    IWalletDirectory directory,
    ITransferRepository transfers,
    IIdempotencyStore idempotency,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ICurrentCaller caller,
    IOptions<IdempotencyOptions> options,
    ILogger<RequestTransferCommandHandler> logger)
    : IRequestHandler<RequestTransferCommand, Result<IdempotentResponse<TransferAcceptedResponse>>>
{
    public async Task<Result<IdempotentResponse<TransferAcceptedResponse>>> Handle(
        RequestTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Ownership first, so a replay never shows another user's earlier answer.
        var sender = await wallets.GetAsync(request.FromWalletId, cancellationToken).ConfigureAwait(false);
        if (sender is null)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.NotFound($"No wallet found by Id: {request.FromWalletId}");
        }

        if (!caller.CanOperate(sender.OwnerId))
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Forbidden();
        }

        var key = IdempotencyKeys.Scope(RequestTransferCommand.Operation, request.FromWalletId, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.FromWalletId, request.ToWalletId, request.Amount });
        var now = clock.GetUtcNow().UtcDateTime;
        var check = await IdempotencyKeys.CheckAsync<TransferAcceptedResponse>(idempotency, key, hash, now, cancellationToken)
            .ConfigureAwait(false);
        if (check.Answer is not null)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Success(check.Answer);
        }

        // The recipient may live on another shard: there it is only read (is it active?); the credit leg decides.
        var found = await directory.FindAsync(request.ToWalletId, cancellationToken).ConfigureAwait(false);
        if (found is not { Wallet: var recipient })
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.NotFound($"No wallet found by Id: {request.ToWalletId}");
        }

        Transfer transfer;
        try
        {
            transfer = Transfer.Request(ShardedId.New(VirtualShard.Of(sender.CustomerId), clock), sender, recipient, Money.Of(request.Amount), clock);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Conflict(rejected.Message);
        }

        transfers.Add(transfer);
        if (found.IsLocal)
        {
            wallets.ConfirmUnchanged(recipient); // accepted on its status: a closure committing meanwhile fails this save
        }

        var response = new TransferAcceptedResponse(transfer.Id, transfer.Status.ToString());
        check.Remember(idempotency, transfer.Id, 202, response, now, options.Value.KeyLifetime);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Conflict(
                "The wallet was changed by another request, or the same idempotency key is in use. Retry the request.");
        }

        LogRequested(logger, transfer.Id, sender.Id, recipient.Id, request.Amount);
        return Result<IdempotentResponse<TransferAcceptedResponse>>.Success(
            IdempotentResponse.Created(response));
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Transfer {TransferId} of {Amount} minor units from wallet {FromWalletId} to {ToWalletId} is waiting for screening")]
    private static partial void LogRequested(ILogger logger, Guid transferId, Guid fromWalletId, Guid toWalletId, long amount);
}
