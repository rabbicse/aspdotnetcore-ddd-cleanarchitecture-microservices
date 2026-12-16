namespace Payout.Domain.Payouts;

/// <summary>The aggregate's port: loads and adds payouts. Changes are committed by the unit of work.</summary>
public interface IPayoutRepository
{
    /// <summary>The payout, tracked for changes, or <see langword="null"/>.</summary>
    Task<Payout?> GetAsync(Guid payoutId, CancellationToken cancellationToken = default);

    /// <summary>The id of the withdrawal's payout, or <see langword="null"/> (withdrawal ids are unique).</summary>
    Task<Guid?> FindIdByWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken = default);

    void Add(Payout payout);
}
