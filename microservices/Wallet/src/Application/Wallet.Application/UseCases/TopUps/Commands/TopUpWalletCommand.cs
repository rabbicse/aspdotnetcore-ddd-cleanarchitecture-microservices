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
using Wallet.Application.UseCases.TopUps.DTOs;
using Wallet.Domain.SeedWork;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.TopUps.Commands;

/// <summary>
/// Case 3, step 1: accepts a top-up from a card. One transaction stores the <see cref="TopUp"/> as <c>Pending</c>, the
/// idempotency record with the 202 response and <c>wallet.card-charge-requested.v1</c> (topic
/// <c>partners.card-charge-requests</c>, keyed and idempotent by the top-up id) in the outbox. Nothing is credited
/// yet: Wallet.Worker credits the wallet when the card gateway approves the charge
/// (<see cref="CompleteTopUpCommand"/>). The same <see cref="IdempotencyKey"/> with the same request returns the first
/// response and changes nothing. Only the wallet's owner (or a <c>wallet:operate</c> operator) may top it up (403).
/// </summary>
/// <param name="WalletId">The wallet to credit.</param>
/// <param name="Amount">Minor units (poisha), 1 to 100,000,000.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header.</param>
public sealed record TopUpWalletCommand(Guid WalletId, long Amount, string IdempotencyKey)
    : IRequest<Result<IdempotentResponse<TopUpAcceptedResponse>>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WalletId);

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
    ITopUpRepository topUps,
    IIdempotencyStore idempotency,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ICurrentCaller caller,
    IOptions<IdempotencyOptions> options,
    ILogger<TopUpWalletCommandHandler> logger)
    : IRequestHandler<TopUpWalletCommand, Result<IdempotentResponse<TopUpAcceptedResponse>>>
{
    public async Task<Result<IdempotentResponse<TopUpAcceptedResponse>>> Handle(
        TopUpWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Ownership first, so a replay never shows another user's earlier answer.
        var wallet = await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IdempotentResponse<TopUpAcceptedResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanOperate(wallet.OwnerId))
        {
            return Result<IdempotentResponse<TopUpAcceptedResponse>>.Forbidden();
        }

        var key = IdempotencyKeys.Scope(TopUpWalletCommand.Operation, request.WalletId, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.WalletId, request.Amount });
        var now = clock.GetUtcNow().UtcDateTime;
        var check = await IdempotencyKeys.CheckAsync<TopUpAcceptedResponse>(idempotency, key, hash, now, cancellationToken)
            .ConfigureAwait(false);
        if (check.Answer is not null)
        {
            return Result<IdempotentResponse<TopUpAcceptedResponse>>.Success(check.Answer);
        }

        TopUp topUp;
        try
        {
            topUp = TopUp.Request(ShardedId.New(VirtualShard.Of(wallet.CustomerId), clock), wallet, Money.Of(request.Amount), clock);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<TopUpAcceptedResponse>>.Conflict(rejected.Message);
        }

        topUps.Add(topUp);
        wallets.ConfirmUnchanged(wallet); // accepted on its status: a suspension committing meanwhile fails this save

        var response = new TopUpAcceptedResponse(topUp.Id, topUp.Status.ToString());
        check.Remember(idempotency, topUp.Id, 202, response, now, options.Value.KeyLifetime);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<IdempotentResponse<TopUpAcceptedResponse>>.Conflict(
                "The same idempotency key is in use by another request. Retry the request.");
        }

        LogRequested(logger, topUp.Id, wallet.Id, request.Amount);
        return Result<IdempotentResponse<TopUpAcceptedResponse>>.Success(IdempotentResponse.Created(response));
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Top-up {TopUpId} of {Amount} minor units to wallet {WalletId} is waiting for the card gateway")]
    private static partial void LogRequested(ILogger logger, Guid topUpId, Guid walletId, long amount);
}
