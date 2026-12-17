using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Withdrawals.DTOs;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.Commands;

/// <summary>
/// Case 6, step 1: starts a withdrawal. One transaction places a hold on the wallet, stores the
/// <see cref="Withdrawal"/> in <c>PayoutPending</c>, stores the idempotency record and adds
/// <c>wallet.payout-requested.v1</c> (topic <c>payout.requests</c>) to the outbox. Not enough available balance is a
/// conflict and nothing is stored. Only the wallet's owner (or a <c>wallet:operate</c> operator) may withdraw (403).
/// </summary>
/// <param name="WalletId">The wallet to pay out from.</param>
/// <param name="Amount">Minor units (poisha), more than zero.</param>
/// <param name="BankAccountRef">An opaque reference to the customer's registered bank account (not an account number).</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header.</param>
public sealed record RequestWithdrawalCommand(Guid WalletId, long Amount, string BankAccountRef, string IdempotencyKey)
    : IRequest<Result<IdempotentResponse<WithdrawalAcceptedResponse>>>
{
    /// <summary>The scope of a withdrawal's idempotency key (with the wallet).</summary>
    public const string Operation = "withdrawal";
}

public sealed class RequestWithdrawalCommandValidator : AbstractValidator<RequestWithdrawalCommand>
{
    public RequestWithdrawalCommandValidator()
    {
        RuleFor(command => command.WalletId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.BankAccountRef).NotEmpty().MaximumLength(Withdrawal.MaxBankAccountRefLength);
        RuleFor(command => command.IdempotencyKey).NotEmpty().MaximumLength(IdempotencyKeys.MaxLength);
    }
}

public sealed partial class RequestWithdrawalCommandHandler(
    IWalletRepository wallets,
    IWithdrawalRepository withdrawals,
    IIdempotencyStore idempotency,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ICurrentCaller caller,
    ILogger<RequestWithdrawalCommandHandler> logger)
    : IRequestHandler<RequestWithdrawalCommand, Result<IdempotentResponse<WithdrawalAcceptedResponse>>>
{
    public async Task<Result<IdempotentResponse<WithdrawalAcceptedResponse>>> Handle(
        RequestWithdrawalCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Ownership first, so a replay never shows another user's earlier answer.
        var wallet = await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanOperate(wallet.OwnerId))
        {
            return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.Forbidden();
        }

        var key = IdempotencyKeys.Scope(RequestWithdrawalCommand.Operation, request.WalletId, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.WalletId, request.Amount, request.BankAccountRef });
        var earlier = await IdempotencyKeys.FindAsync<WithdrawalAcceptedResponse>(idempotency, key, hash, cancellationToken)
            .ConfigureAwait(false);
        if (earlier is not null)
        {
            return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.Success(earlier);
        }

        Withdrawal withdrawal;
        try
        {
            withdrawal = Withdrawal.Request(
                Guid.CreateVersion7(clock.GetUtcNow()), wallet, Money.Of(request.Amount), request.BankAccountRef, clock);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.Conflict(rejected.Message);
        }

        withdrawals.Add(withdrawal);

        var response = new WithdrawalAcceptedResponse(withdrawal.Id, withdrawal.Status.ToString());
        IdempotencyKeys.Remember(idempotency, key, hash, 202, response, clock.GetUtcNow().UtcDateTime);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.Conflict(
                "The wallet was changed by another request, or the same idempotency key is in use. Retry the request.");
        }

        // The bank account reference is not logged: it identifies the customer's account.
        LogRequested(logger, withdrawal.Id, wallet.Id, request.Amount);
        return Result<IdempotentResponse<WithdrawalAcceptedResponse>>.Success(
            IdempotentResponse.Created(response));
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Withdrawal {WithdrawalId} of {Amount} minor units from wallet {WalletId} is waiting for the payout")]
    private static partial void LogRequested(ILogger logger, Guid withdrawalId, Guid walletId, long amount);
}
