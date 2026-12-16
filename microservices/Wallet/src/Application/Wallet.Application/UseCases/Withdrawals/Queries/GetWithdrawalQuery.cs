using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.UseCases.Withdrawals.DTOs;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.Queries;

/// <summary>Where a withdrawal stands.</summary>
public sealed record GetWithdrawalQuery(Guid WithdrawalId) : IRequest<Result<WithdrawalResponse>>;

public sealed class GetWithdrawalQueryHandler(IWithdrawalRepository withdrawals)
    : IRequestHandler<GetWithdrawalQuery, Result<WithdrawalResponse>>
{
    public async Task<Result<WithdrawalResponse>> Handle(GetWithdrawalQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var withdrawal = await withdrawals.GetAsync(request.WithdrawalId, cancellationToken).ConfigureAwait(false);
        return withdrawal is null
            ? Result<WithdrawalResponse>.NotFound($"No withdrawal found by Id: {request.WithdrawalId}")
            : Result<WithdrawalResponse>.Success(WithdrawalResponse.From(withdrawal));
    }
}
