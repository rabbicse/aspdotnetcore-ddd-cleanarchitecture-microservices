using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Application.UseCases.Withdrawals.DTOs;

namespace Wallet.Application.UseCases.Withdrawals.Queries;

/// <summary>
/// A wallet's withdrawal history (<c>GET /api/wallets/{walletId}/withdrawals</c>), newest first, <see cref="Limit"/>
/// at a time from <see cref="Offset"/>. The wallet's owner and operators (<c>wallet:read</c>) only, 403 otherwise.
/// </summary>
public sealed record GetWalletWithdrawalsQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit, int Offset = 0)
    : IRequest<Result<IReadOnlyList<WithdrawalResponse>>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WalletId);
}

public sealed class GetWalletWithdrawalsQueryValidator : AbstractValidator<GetWalletWithdrawalsQuery>
{
    public GetWalletWithdrawalsQueryValidator()
    {
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
        RuleFor(query => query.Offset).GreaterThanOrEqualTo(0);
    }
}

public sealed class GetWalletWithdrawalsQueryHandler(IWalletReadStore reads, ICurrentCaller caller)
    : IRequestHandler<GetWalletWithdrawalsQuery, Result<IReadOnlyList<WithdrawalResponse>>>
{
    public async Task<Result<IReadOnlyList<WithdrawalResponse>>> Handle(
        GetWalletWithdrawalsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await reads.GetWalletAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IReadOnlyList<WithdrawalResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanRead(wallet.OwnerId))
        {
            return Result<IReadOnlyList<WithdrawalResponse>>.Forbidden();
        }

        var page = await reads.GetWithdrawalsAsync(request.WalletId, request.Offset, request.Limit, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<WithdrawalResponse>>.Success([.. page.Select(WithdrawalResponse.From)]);
    }
}
