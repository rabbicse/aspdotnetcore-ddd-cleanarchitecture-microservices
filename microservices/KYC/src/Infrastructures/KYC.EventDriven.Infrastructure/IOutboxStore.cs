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
}
