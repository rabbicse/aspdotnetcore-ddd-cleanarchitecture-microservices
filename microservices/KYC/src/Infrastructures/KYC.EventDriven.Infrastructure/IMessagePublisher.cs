namespace KYC.EventDriven.Infrastructure;

/// <summary>The transport the outbox relay delivers to (Kafka, in this solution).</summary>
public interface IMessagePublisher
{
    /// <summary>Publishes the message and returns once the broker has acknowledged it. Throws if it was not accepted.</summary>
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}
