using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>A payout reserved for one processor until its lease runs out.</summary>
/// <param name="PayoutId">The payout.</param>
/// <param name="LeaseToken">Proves the reservation: changes are saved only while the payout still carries it.</param>
public sealed record PayoutClaim(Guid PayoutId, Guid LeaseToken);

/// <summary>
/// The durable queue of due payouts: the payouts table itself. Competing processors claim disjoint sets (PostgreSQL
/// <c>FOR UPDATE SKIP LOCKED</c>), each under a lease; a processor that dies loses its claims when the lease ends.
/// </summary>
public interface IPayoutClaimStore
{
    /// <summary>
    /// Reserves up to <paramref name="maxCount"/> pending payouts that are due at <paramref name="now"/> and not leased
    /// by a live processor, for <paramref name="lease"/>.
    /// </summary>
    Task<IReadOnlyList<PayoutClaim>> ClaimDueAsync(
        string processorId, int maxCount, TimeSpan lease, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// The claimed payout, tracked; <see langword="null"/> if its lease has passed to another processor. Saving it
    /// (the unit of work) fails with a concurrency error if the lease is lost in the meantime.
    /// </summary>
    Task<PayoutAggregate?> LoadClaimedAsync(PayoutClaim claim, CancellationToken cancellationToken);

    /// <summary>Ends the lease on the tracked payout; saved with the next unit of work.</summary>
    void Release(PayoutAggregate payout);

    /// <summary>
    /// Ends any lease on the tracked payout and gives it a new concurrency token, saved with the next unit of work: a
    /// processor that holds a lease on it, and any other change made from the same earlier read, can no longer save.
    /// For changes made outside a claim (the bank's answers).
    /// </summary>
    void Fence(PayoutAggregate payout);
}
