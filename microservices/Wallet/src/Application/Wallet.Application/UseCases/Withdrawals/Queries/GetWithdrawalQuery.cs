using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Withdrawals.DTOs;

namespace Wallet.Application.UseCases.Withdrawals.Queries;

/// <summary>Where a withdrawal stands. The wallet's owner and operators only (403 otherwise).</summary>
public sealed record GetWithdrawalQuery(Guid WithdrawalId) : IRequest<Result<WithdrawalResponse>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WithdrawalId);
}

public sealed class GetWithdrawalQueryHandler(IWalletReadStore reads, ICurrentCaller caller)
    : IRequestHandler<GetWithdrawalQuery, Result<WithdrawalResponse>>
{
    public async Task<Result<WithdrawalResponse>> Handle(GetWithdrawalQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var withdrawal = await reads.GetWithdrawalAsync(request.WithdrawalId, cancellationToken).ConfigureAwait(false);
        if (withdrawal is null)
        {
            return Result<WithdrawalResponse>.NotFound($"No withdrawal found by Id: {request.WithdrawalId}");
        }

        if (!caller.IsOperator)
        {
            var wallet = await reads.GetWalletAsync(withdrawal.WalletId, cancellationToken).ConfigureAwait(false);
            if (!caller.Owns(wallet?.OwnerId))
            {
                return Result<WithdrawalResponse>.Forbidden();
            }
        }

        return Result<WithdrawalResponse>.Success(WithdrawalResponse.From(withdrawal));
    }
}
