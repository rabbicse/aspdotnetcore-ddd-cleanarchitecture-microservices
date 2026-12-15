namespace KYC.EventDriven.Infrastructure;

/// <summary>The transport the outbox relay delivers to (Kafka, in this solution).</summary>
public interface IMessagePublisher
{
    /// <summary>The messaging system, as OpenTelemetry's <c>messaging.system</c> (for example <c>kafka</c>).</summary>
    string? MessagingSystem => null;

    /// <summary>Where messages go (the topic), as OpenTelemetry's <c>messaging.destination.name</c>.</summary>
    string? DestinationName => null;

    /// <summary>
    /// Publishes the message and returns once the broker has acknowledged it. Throws if it was not accepted.
    /// The transport propagates the W3C trace context: that of <see cref="System.Diagnostics.Activity.Current"/>
    /// (the relay's publish span) or, without one, the one stored on the message.
    /// </summary>
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}
