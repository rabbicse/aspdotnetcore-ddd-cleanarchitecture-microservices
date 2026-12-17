using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Wallets.DTOs;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.Commands;

/// <summary>
/// Case 3: tops up a wallet from a card. One local transaction: the (fake) card gateway approves, the wallet is
/// credited, the ledger posting (wallet +, card gateway −), the idempotency record and <c>wallet.topped-up.v1</c> in
/// the outbox are saved together. The same <see cref="IdempotencyKey"/> with the same request returns the first
/// response and changes nothing. Only the wallet's owner (or a <c>wallet:operate</c> operator) may top it up (403).
/// </summary>
/// <param name="WalletId">The wallet to credit.</param>
/// <param name="Amount">Minor units (poisha), 1 to 100,000,000.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header.</param>
public sealed record TopUpWalletCommand(Guid WalletId, long Amount, string IdempotencyKey)
    : IRequest<Result<IdempotentResponse<TopUpResponse>>>
{
    /// <summary>The scope of a top-up's idempotency key.</summary>
    public const string Operation = "top-up";
}

public sealed class TopUpWalletCommandValidator : AbstractValidator<TopUpWalletCommand>
{
    public TopUpWalletCommandValidator()
    {
        RuleFor(command => command.WalletId).NotEmpty();
        RuleFor(command => command.Amount)
            .GreaterThan(0)
            .LessThanOrEqualTo(WalletAccount.MaxTopUp.MinorUnits)
            .WithMessage($"'Amount' must be 1 to {WalletAccount.MaxTopUp.MinorUnits} minor units.");
        RuleFor(command => command.IdempotencyKey).NotEmpty().MaximumLength(IdempotencyKeys.MaxLength);
    }
}

public sealed partial class TopUpWalletCommandHandler(
    IWalletRepository wallets,
    ILedger ledger,
    IIdempotencyStore idempotency,
    ICardGateway cardGateway,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ICurrentCaller caller,
    ILogger<TopUpWalletCommandHandler> logger)
    : IRequestHandler<TopUpWalletCommand, Result<IdempotentResponse<TopUpResponse>>>
{
    public async Task<Result<IdempotentResponse<TopUpResponse>>> Handle(
        TopUpWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Ownership first, so a replay never shows another user's earlier answer.
        var wallet = await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IdempotentResponse<TopUpResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanOperate(wallet.OwnerId))
        {
            return Result<IdempotentResponse<TopUpResponse>>.Forbidden();
        }

        var key = IdempotencyKeys.Scope(TopUpWalletCommand.Operation, request.WalletId, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.WalletId, request.Amount });
        var earlier = await IdempotencyKeys.FindAsync<TopUpResponse>(idempotency, key, hash, cancellationToken).ConfigureAwait(false);
        if (earlier is not null)
        {
            return Result<IdempotentResponse<TopUpResponse>>.Success(earlier);
        }

        // Derived from the key: a retry after a failed save charges the same top-up, which the gateway does once.
        var topUpId = IdempotencyKeys.DeterministicId(key);
        var charge = await cardGateway.ChargeAsync(topUpId, request.Amount, Money.Bdt, cancellationToken).ConfigureAwait(false);
        if (!charge.Approved)
        {
            LogDeclined(logger, topUpId, charge.DeclineReason ?? ReasonCode.Unknown);
            return Result<IdempotentResponse<TopUpResponse>>.Conflict("The card was declined.");
        }

        Posting posting;
        try
        {
            posting = wallet.TopUp(topUpId, Money.Of(request.Amount), clock);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<TopUpResponse>>.Conflict(rejected.Message);
        }

        ledger.Append(posting);

        var response = new TopUpResponse(
            topUpId, wallet.Id, request.Amount, wallet.Currency, wallet.Balance.MinorUnits, wallet.AvailableBalance.MinorUnits);
        IdempotencyKeys.Remember(idempotency, key, hash, 201, response, clock.GetUtcNow().UtcDateTime);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<IdempotentResponse<TopUpResponse>>.Conflict(
                "The wallet was changed by another request, or the same idempotency key is in use. Retry the request.");
        }

        LogToppedUp(logger, topUpId, wallet.Id, request.Amount);
        return Result<IdempotentResponse<TopUpResponse>>.Success(IdempotentResponse.Created(response));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} credited {Amount} minor units to wallet {WalletId}")]
    private static partial void LogToppedUp(ILogger logger, Guid topUpId, Guid walletId, long amount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Top-up {TopUpId} declined by the card gateway: {Reason}")]
    private static partial void LogDeclined(ILogger logger, Guid topUpId, string reason);
}
