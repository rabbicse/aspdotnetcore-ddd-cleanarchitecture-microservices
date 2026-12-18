using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.UseCases.TopUps.DTOs;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.TopUps.Queries;

/// <summary>Where a top-up stands. The wallet's owner and operators only (403 otherwise).</summary>
public sealed record GetTopUpQuery(Guid TopUpId) : IRequest<Result<TopUpResponse>>;

public sealed class GetTopUpQueryHandler(ITopUpRepository topUps, IWalletRepository wallets, ICurrentCaller caller)
    : IRequestHandler<GetTopUpQuery, Result<TopUpResponse>>
{
    public async Task<Result<TopUpResponse>> Handle(GetTopUpQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var topUp = await topUps.GetAsync(request.TopUpId, cancellationToken).ConfigureAwait(false);
        if (topUp is null)
        {
            return Result<TopUpResponse>.NotFound($"No top-up found by Id: {request.TopUpId}");
        }

        if (!caller.IsOperator)
        {
            var wallet = await wallets.GetAsync(topUp.WalletId, cancellationToken).ConfigureAwait(false);
            if (!caller.Owns(wallet?.OwnerId))
            {
                return Result<TopUpResponse>.Forbidden();
            }
        }

        return Result<TopUpResponse>.Success(TopUpResponse.From(topUp));
    }
}
