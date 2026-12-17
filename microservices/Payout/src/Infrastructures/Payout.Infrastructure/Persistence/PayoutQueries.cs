using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Payout.Application.UseCases.Payouts.DTOs;
using Payout.Application.UseCases.Payouts.Queries;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.Persistence;

/// <summary>Reads payouts without tracking. The beneficiary reference is masked on the way out.</summary>
internal sealed class PayoutQueries(PayoutDbContext dbContext) : IPayoutQueries
{
    public Task<PayoutDto?> GetByIdAsync(Guid payoutId, CancellationToken cancellationToken) =>
        FirstAsync(payout => payout.Id == payoutId, cancellationToken);

    public Task<PayoutDto?> GetByWithdrawalIdAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
        FirstAsync(payout => payout.WithdrawalId == withdrawalId, cancellationToken);

    private async Task<PayoutDto?> FirstAsync(Expression<Func<PayoutAggregate, bool>> predicate, CancellationToken cancellationToken)
    {
        var payout = await dbContext.Payouts.AsNoTracking().FirstOrDefaultAsync(predicate, cancellationToken).ConfigureAwait(false);
        return payout is null
            ? null
            : new PayoutDto(
                payout.Id,
                payout.WithdrawalId,
                payout.WalletId,
                payout.Amount,
                payout.Currency,
                PayoutDto.Mask(payout.BeneficiaryRef),
                payout.Status.ToString(),
                payout.Attempts,
                payout.NextAttemptAt,
                payout.BankReference,
                payout.FailureReason,
                payout.LastError,
                payout.CreatedAt,
                payout.UpdatedAt,
                payout.CompletedAt);
    }
}
