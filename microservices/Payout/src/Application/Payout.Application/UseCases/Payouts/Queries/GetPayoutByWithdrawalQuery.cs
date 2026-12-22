using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Payout.Application.UseCases.Payouts.DTOs;

namespace Payout.Application.UseCases.Payouts.Queries;

/// <summary>The payout of a withdrawal (there is at most one).</summary>
public sealed record GetPayoutByWithdrawalQuery(Guid WithdrawalId) : IRequest<Result<PayoutDto>>;

/// <summary>The withdrawal id is required (the API passes <see cref="Guid.Empty"/> when the query parameter is missing).</summary>
public sealed class GetPayoutByWithdrawalQueryValidator : AbstractValidator<GetPayoutByWithdrawalQuery>
{
    public GetPayoutByWithdrawalQueryValidator()
    {
        RuleFor(query => query.WithdrawalId)
            .NotEmpty()
            .OverridePropertyName("withdrawalId")
            .WithMessage("Query parameter 'withdrawalId' (a UUID) is required.");
    }
}

public sealed class GetPayoutByWithdrawalQueryHandler(IPayoutQueries queries)
    : IRequestHandler<GetPayoutByWithdrawalQuery, Result<PayoutDto>>
{
    public async Task<Result<PayoutDto>> Handle(GetPayoutByWithdrawalQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payout = await queries.GetByWithdrawalIdAsync(request.WithdrawalId, cancellationToken).ConfigureAwait(false);
        return payout is null
            ? Result<PayoutDto>.NotFound($"No payout found for withdrawal {request.WithdrawalId}.")
            : Result<PayoutDto>.Success(payout);
    }
}
