using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Wallets.DTOs;

namespace Wallet.Application.UseCases.Wallets.Queries;

// Wallet has no separate read model: its queries read the same tables through IWalletReadStore, on the standby when
// ConnectionStrings:WalletReadConnection is set (else the primary). A standby may be slightly behind; a client that
// sends back a write's X-Read-After waits until the standby has replayed it (docs/wallet/README.md).

/// <summary>A wallet by its id. Its owner and operators only (403 otherwise).</summary>
public sealed record GetWalletQuery(Guid WalletId) : IRequest<Result<WalletResponse>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WalletId);
}

/// <summary>
/// A customer's wallet (one per verified customer). Its owner and operators get the whole wallet; anyone else gets
/// only <see cref="WalletSummaryResponse"/> (id, customer, currency), enough to send the customer a transfer.
/// </summary>
public sealed record GetWalletByCustomerQuery(Guid CustomerId) : IRequest<Result<WalletLookup>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForCustomer(CustomerId);
}

/// <summary>
/// The caller's own wallet (<c>GET /api/wallets/me</c>). Without a user (auth off) there is none: 404. Not routed: the
/// owner id is not the shard key, so <see cref="IWalletOwnerLookup"/> asks every shard.
/// </summary>
public sealed record GetMyWalletQuery : IRequest<Result<WalletResponse>>;

/// <summary>A wallet's ledger lines, newest first.</summary>
public sealed record GetLedgerQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit)
    : IRequest<Result<IReadOnlyList<LedgerEntryResponse>>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WalletId);

    public const int DefaultLimit = 50;
    public const int MaxLimit = 500;
}

public sealed class GetWalletByCustomerQueryValidator : AbstractValidator<GetWalletByCustomerQuery>
{
    public GetWalletByCustomerQueryValidator() => RuleFor(query => query.CustomerId).NotEmpty();
}

public sealed class GetLedgerQueryValidator : AbstractValidator<GetLedgerQuery>
{
    public GetLedgerQueryValidator() =>
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
}

public sealed class WalletQueryHandlers(IWalletReadStore reads, ICurrentCaller caller, IWalletOwnerLookup owners) :
    IRequestHandler<GetWalletQuery, Result<WalletResponse>>,
    IRequestHandler<GetWalletByCustomerQuery, Result<WalletLookup>>,
    IRequestHandler<GetMyWalletQuery, Result<WalletResponse>>,
    IRequestHandler<GetLedgerQuery, Result<IReadOnlyList<LedgerEntryResponse>>>
{
    public async Task<Result<WalletResponse>> Handle(GetWalletQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await reads.GetWalletAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<WalletResponse>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        return caller.CanRead(wallet.OwnerId)
            ? Result<WalletResponse>.Success(WalletResponse.From(wallet))
            : Result<WalletResponse>.Forbidden();
    }

    public async Task<Result<WalletLookup>> Handle(GetWalletByCustomerQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await reads.GetWalletByCustomerAsync(request.CustomerId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<WalletLookup>.NotFound($"No wallet found for customer: {request.CustomerId}");
        }

        // Anyone signed in may find a customer's wallet id (to send them a transfer), but not its balance or history.
        return Result<WalletLookup>.Success(new WalletLookup(
            caller.CanRead(wallet.OwnerId) ? WalletResponse.From(wallet) : null,
            WalletSummaryResponse.From(wallet)));
    }

    public async Task<Result<WalletResponse>> Handle(GetMyWalletQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (caller.Subject is not { } subject)
        {
            return Result<WalletResponse>.NotFound("There is no signed-in user, so there is no wallet of theirs.");
        }

        var wallet = await owners.FindLiveWalletAsync(subject, cancellationToken).ConfigureAwait(false);
        return wallet is null
            ? Result<WalletResponse>.NotFound("You have no wallet (yet). It opens when KYC verifies you.")
            : Result<WalletResponse>.Success(WalletResponse.From(wallet));
    }

    public async Task<Result<IReadOnlyList<LedgerEntryResponse>>> Handle(GetLedgerQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await reads.GetWalletAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IReadOnlyList<LedgerEntryResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanRead(wallet.OwnerId))
        {
            return Result<IReadOnlyList<LedgerEntryResponse>>.Forbidden();
        }

        var entries = await reads.GetLedgerAsync(request.WalletId, request.Limit, cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<LedgerEntryResponse>>.Success([.. entries.Select(LedgerEntryResponse.From)]);
    }
}
