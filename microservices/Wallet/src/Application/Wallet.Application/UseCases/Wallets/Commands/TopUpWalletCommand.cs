using System.Text.Json;
using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Wallets.DTOs;
using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.Commands;

/// <summary>
/// Case 3: tops up a wallet from a card, in three steps: the idempotency key is committed "in flight" with a new top-up
/// id; the (fake) card gateway is charged, keyed by that top-up id; then one transaction credits the wallet, appends the
/// ledger posting (wallet +, card gateway −), completes the idempotency record with the response and stages
/// <c>wallet.topped-up.v1</c> in the outbox. A retry resumes with the same top-up id, so the card is charged once. The same <see cref="IdempotencyKey"/> with the same request returns the first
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
    IOptions<IdempotencyOptions> options,
    ILogger<TopUpWalletCommandHandler> logger)
    : IRequestHandler<TopUpWalletCommand, Result<IdempotentResponse<TopUpResponse>>>
{
    private const string Retry =
        "The wallet was changed by another request, or the same idempotency key is in use. Retry the request.";

    public async Task<Result<IdempotentResponse<TopUpResponse>>> Handle(
        TopUpWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = options.Value;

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
        var now = clock.GetUtcNow().UtcDateTime;
        var check = await IdempotencyKeys.CheckAsync<TopUpResponse>(idempotency, key, hash, now, cancellationToken)
            .ConfigureAwait(false);
        if (check.Answer is not null)
        {
            return Result<IdempotentResponse<TopUpResponse>>.Success(check.Answer);
        }

        // Step 1: commit the key in flight, with the top-up id, before the card is charged. A retry while this request
        // runs gets 409 "in progress"; a retry after it died (the lease ran out) resumes with the same top-up id, which
        // the gateway charges once.
        IdempotencyRecord record;
        Guid topUpId;
        if (check.CanResume)
        {
            record = check.Existing!;
            topUpId = record.ResourceId!.Value;
            record.TakeOver(now, settings.InFlightLease);
            LogResumed(logger, topUpId);
        }
        else
        {
            topUpId = Guid.CreateVersion7(clock.GetUtcNow());
            record = check.Begin(idempotency, topUpId, now, settings.KeyLifetime, settings.InFlightLease);
        }

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<IdempotentResponse<TopUpResponse>>.Conflict(Retry);
        }

        var lease = record.Version;

        // Step 2: the charge, keyed by the top-up id.
        var charge = await cardGateway.ChargeAsync(topUpId, request.Amount, Money.Bdt, cancellationToken).ConfigureAwait(false);
        if (!charge.Approved)
        {
            // Nothing was taken: free the key so the client may try again.
            LogDeclined(logger, topUpId, charge.DeclineReason ?? ReasonCode.Unknown);
            idempotency.Remove(record);
            await TrySaveAsync(cancellationToken).ConfigureAwait(false);
            return Result<IdempotentResponse<TopUpResponse>>.Conflict("The card was declined.");
        }

        // Step 3: one transaction: the credit, the ledger posting, the key completed with the response, the event.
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
        record.Complete(201, JsonSerializer.Serialize(response, IdempotencyKeys.Json));

        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            // The card is charged but the credit did not commit (the wallet changed meanwhile). End the lease so the
            // client's retry resumes the top-up at once: same top-up id, no second charge.
            await idempotency.ReleaseAsync(key, lease, clock.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
            return Result<IdempotentResponse<TopUpResponse>>.Conflict(Retry);
        }

        LogToppedUp(logger, topUpId, wallet.Id, request.Amount);
        return Result<IdempotentResponse<TopUpResponse>>.Success(IdempotentResponse.Created(response));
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} resumed after its earlier request stopped")]
    private static partial void LogResumed(ILogger logger, Guid topUpId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} credited {Amount} minor units to wallet {WalletId}")]
    private static partial void LogToppedUp(ILogger logger, Guid topUpId, Guid walletId, long amount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Top-up {TopUpId} declined by the card gateway: {Reason}")]
    private static partial void LogDeclined(ILogger logger, Guid topUpId, string reason);
}
