using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Payout.Application.UseCases.Payouts.DTOs;

namespace Payout.Application.UseCases.Payouts.Queries;

/// <summary>One payout by its id.</summary>
public sealed record GetPayoutQuery(Guid PayoutId) : IRequest<Result<PayoutDto>>;

public sealed class GetPayoutQueryHandler(IPayoutQueries queries) : IRequestHandler<GetPayoutQuery, Result<PayoutDto>>
{
    public async Task<Result<PayoutDto>> Handle(GetPayoutQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payout = await queries.GetByIdAsync(request.PayoutId, cancellationToken).ConfigureAwait(false);
        return payout is null
            ? Result<PayoutDto>.NotFound($"No payout found by id {request.PayoutId}.")
            : Result<PayoutDto>.Success(payout);
    }
}
