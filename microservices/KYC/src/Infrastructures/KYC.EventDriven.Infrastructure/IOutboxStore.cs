namespace KYC.EventDriven.Infrastructure;

/// <summary>Storage the outbox relay reads from. Implemented over the service's database.</summary>
public interface IOutboxStore
{
    /// <summary>
    /// Locks up to <paramref name="batchSize"/> due, unpublished messages for <paramref name="lease"/> and returns them
    /// oldest first. Several relay instances can run at once: a message is claimed by at most one.
    /// </summary>
    Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int batchSize, TimeSpan lease, DateTime nowUtc, CancellationToken cancellationToken);

    Task MarkPublishedAsync(OutboxMessage message, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Records a failed attempt and releases the lock. Dead-letters the message at <paramref name="maxAttempts"/>.</summary>
    Task MarkFailedAsync(OutboxMessage message, string errorMessage, DateTime nowUtc, DateTime nextAttemptUtc, int maxAttempts, CancellationToken cancellationToken);

    /// <summary>
    /// How much is waiting, for the outbox gauges. Only called while something collects those metrics.
    /// A store that cannot tell returns <see langword="null"/>.
    /// </summary>
    Task<OutboxBacklog?> GetBacklogAsync(CancellationToken cancellationToken) => Task.FromResult<OutboxBacklog?>(null);
}

/// <summary>The outbox's backlog at one moment.</summary>
/// <param name="Pending">Messages not yet published and not dead-lettered.</param>
/// <param name="DeadLettered">Messages given up on; they need an operator.</param>
/// <param name="OldestPendingOccurredOnUtc">When the oldest pending event happened, or null when nothing is pending.</param>
public sealed record OutboxBacklog(long Pending, long DeadLettered, DateTime? OldestPendingOccurredOnUtc);
