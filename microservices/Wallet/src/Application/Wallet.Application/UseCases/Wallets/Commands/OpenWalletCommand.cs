using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.Commands;

/// <summary>
/// Case 1: KYC verified a customer (<c>kyc.customer-verified.v1</c>). Records the local verified-customer copy and opens
/// the customer's wallet with a zero balance, which publishes <c>wallet.opened.v1</c>. A customer who already has a
/// wallet keeps it: a suspended one (KYC sent the customer back to Pending, or rejected them) is reactivated, an active
/// one is left as is, a closed one stays closed. Returns the wallet's id. The wallet belongs to <see cref="OwnerId"/>
/// (the event's <c>ownerId</c>): only that user and operators may use it.
/// </summary>
public sealed record OpenWalletCommand(Guid CustomerId, DateTime VerifiedOn, string? OwnerId = null) : IRequest<Result<Guid>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(CustomerId);
}

public sealed class OpenWalletCommandValidator : AbstractValidator<OpenWalletCommand>
{
    public OpenWalletCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.OwnerId).NotEmpty().MaximumLength(Owner.MaxLength).When(command => command.OwnerId is not null);
    }
}

public sealed partial class OpenWalletCommandHandler(
    IVerifiedCustomerRepository customers,
    IWalletRepository wallets,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<OpenWalletCommandHandler> logger) : IRequestHandler<OpenWalletCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(OpenWalletCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await customers.FindAsync(request.CustomerId, cancellationToken).ConfigureAwait(false) is null)
        {
            customers.Add(VerifiedCustomer.Record(request.CustomerId, request.VerifiedOn, request.OwnerId));
        }

        var existing = await wallets.GetByCustomerIdAsync(request.CustomerId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return await ReactivateAsync(existing, request.VerifiedOn, cancellationToken).ConfigureAwait(false);
        }

        var wallet = WalletAccount.Open(
            ShardedId.New(VirtualShard.Of(request.CustomerId), clock), request.CustomerId, clock, request.OwnerId, request.VerifiedOn);
        wallets.Add(wallet);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            // Another delivery opened it at the same moment (unique customer_id); the retry finds it.
            return Result<Guid>.Conflict("The wallet is being opened by another request.");
        }

        LogOpened(logger, wallet.Id, request.CustomerId);
        return Result<Guid>.Success(wallet.Id);
    }

    private async Task<Result<Guid>> ReactivateAsync(WalletAccount wallet, DateTime verifiedOn, CancellationToken cancellationToken)
    {
        var loadedVersion = wallet.Version;
        var outcome = wallet.Reactivate(clock, verifiedOn);

        // Saved when the wallet changed: reactivated, or an active wallet confirmed by a newer verification.
        if (wallet.Version != loadedVersion)
        {
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException)
            {
                return Result<Guid>.Conflict("The wallet was changed by another request. Retry.");
            }
        }

        if (outcome != TransitionOutcome.Applied)
        {
            LogAlreadyOpen(logger, wallet.Id, wallet.CustomerId, wallet.Status);
            return Result<Guid>.Success(wallet.Id);
        }

        LogReactivated(logger, wallet.Id, wallet.CustomerId);
        return Result<Guid>.Success(wallet.Id);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Wallet {WalletId} opened for customer {CustomerId}")]
    private static partial void LogOpened(ILogger logger, Guid walletId, Guid customerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wallet {WalletId} of customer {CustomerId} already exists ({Status}); left as is")]
    private static partial void LogAlreadyOpen(ILogger logger, Guid walletId, Guid customerId, WalletStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wallet {WalletId} of customer {CustomerId} reactivated: KYC verified the customer again")]
    private static partial void LogReactivated(ILogger logger, Guid walletId, Guid customerId);
}
