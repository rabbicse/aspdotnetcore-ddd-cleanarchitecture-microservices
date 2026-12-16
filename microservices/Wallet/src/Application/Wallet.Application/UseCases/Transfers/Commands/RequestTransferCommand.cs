using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Commands;

/// <summary>
/// Case 4, step 1: starts a P2P transfer. One transaction places a hold on the sender's wallet, stores the
/// <see cref="Transfer"/> in <c>Screening</c>, stores the idempotency record and adds
/// <c>wallet.transfer-screening-requested.v1</c> (topic <c>screening.requests</c>) to the outbox. Not enough available
/// balance is a conflict and nothing is stored.
/// </summary>
public sealed record RequestTransferCommand(Guid FromWalletId, Guid ToWalletId, long Amount, string IdempotencyKey)
    : IRequest<Result<IdempotentResponse<TransferAcceptedResponse>>>
{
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
    ITransferRepository transfers,
    IIdempotencyStore idempotency,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<RequestTransferCommandHandler> logger)
    : IRequestHandler<RequestTransferCommand, Result<IdempotentResponse<TransferAcceptedResponse>>>
{
    public async Task<Result<IdempotentResponse<TransferAcceptedResponse>>> Handle(
        RequestTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var key = IdempotencyKeys.Scope(RequestTransferCommand.Operation, request.FromWalletId, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.FromWalletId, request.ToWalletId, request.Amount });
        var earlier = await IdempotencyKeys.FindAsync<TransferAcceptedResponse>(idempotency, key, hash, cancellationToken)
            .ConfigureAwait(false);
        if (earlier is not null)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Success(earlier);
        }

        var sender = await wallets.GetAsync(request.FromWalletId, cancellationToken).ConfigureAwait(false);
        if (sender is null)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.NotFound($"No wallet found by Id: {request.FromWalletId}");
        }

        var recipient = await wallets.GetAsync(request.ToWalletId, cancellationToken).ConfigureAwait(false);
        if (recipient is null)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.NotFound($"No wallet found by Id: {request.ToWalletId}");
        }

        Transfer transfer;
        try
        {
            transfer = Transfer.Request(Guid.CreateVersion7(clock.GetUtcNow()), sender, recipient, Money.Of(request.Amount), clock);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<TransferAcceptedResponse>>.Conflict(rejected.Message);
        }

        transfers.Add(transfer);

        var response = new TransferAcceptedResponse(transfer.Id, transfer.Status.ToString());
        IdempotencyKeys.Remember(idempotency, key, hash, 202, response, clock.GetUtcNow().UtcDateTime);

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
