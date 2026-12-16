using Payout.Application.UseCases.Payouts.DTOs;

namespace Payout.Application.UseCases.Payouts.Queries;

/// <summary>The query side's port. Payout has no separate read model: it reads its own tables, without tracking.</summary>
public interface IPayoutQueries
{
    Task<PayoutDto?> GetByIdAsync(Guid payoutId, CancellationToken cancellationToken);

    Task<PayoutDto?> GetByWithdrawalIdAsync(Guid withdrawalId, CancellationToken cancellationToken);
}
