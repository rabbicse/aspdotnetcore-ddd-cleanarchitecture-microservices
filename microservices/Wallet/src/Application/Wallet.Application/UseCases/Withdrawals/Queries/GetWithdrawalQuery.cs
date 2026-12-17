using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.UseCases.Withdrawals.DTOs;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.Queries;

/// <summary>Where a withdrawal stands. The wallet's owner and operators only (403 otherwise).</summary>
public sealed record GetWithdrawalQuery(Guid WithdrawalId) : IRequest<Result<WithdrawalResponse>>;

public sealed class GetWithdrawalQueryHandler(
    IWithdrawalRepository withdrawals, IWalletRepository wallets, ICurrentCaller caller)
    : IRequestHandler<GetWithdrawalQuery, Result<WithdrawalResponse>>
{
    public async Task<Result<WithdrawalResponse>> Handle(GetWithdrawalQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var withdrawal = await withdrawals.GetAsync(request.WithdrawalId, cancellationToken).ConfigureAwait(false);
        if (withdrawal is null)
        {
            return Result<WithdrawalResponse>.NotFound($"No withdrawal found by Id: {request.WithdrawalId}");
        }

        if (!caller.IsOperator)
        {
            var wallet = await wallets.GetAsync(withdrawal.WalletId, cancellationToken).ConfigureAwait(false);
            if (!caller.Owns(wallet?.OwnerId))
            {
                return Result<WithdrawalResponse>.Forbidden();
            }
        }

        return Result<WithdrawalResponse>.Success(WithdrawalResponse.From(withdrawal));
    }
}
