using Microsoft.EntityFrameworkCore;
using Payout.Domain.Payouts;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.Persistence;

internal sealed class PayoutRepository(PayoutDbContext dbContext) : IPayoutRepository
{
    public Task<PayoutAggregate?> GetAsync(Guid payoutId, CancellationToken cancellationToken = default) =>
        dbContext.Payouts.FirstOrDefaultAsync(payout => payout.Id == payoutId, cancellationToken);

    public async Task<Guid?> FindIdByWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken = default) =>
        await dbContext.Payouts.AsNoTracking()
            .Where(payout => payout.WithdrawalId == withdrawalId)
            .Select(payout => (Guid?)payout.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public void Add(PayoutAggregate payout) => dbContext.Payouts.Add(payout);
}
