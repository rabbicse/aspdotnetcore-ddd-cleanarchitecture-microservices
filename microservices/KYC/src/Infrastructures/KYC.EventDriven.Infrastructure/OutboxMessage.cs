using KYC.Application.Abstractions;
namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// An integration event waiting to be delivered. It is written in the same database transaction as the change
/// that caused it, and a relay delivers it afterwards, so an event is published if, and only if, the change committed.
/// </summary>
public sealed class OutboxMessage
{
    public const int MaxNameLength = 200;

    public const int MaxErrorLength = 2000;

    /// <summary>The id of the integration event.</summary>
    public Guid Id { get; set; }

    /// <summary>The wire name of the event.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The partition key of the event.</summary>
    public Guid PartitionKey { get; set; }

    /// <summary>The event as JSON.</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTime OccurredOnUtc { get; set; }

    /// <summary>Set when the broker accepted the message.</summary>
    public DateTime? PublishedOnUtc { get; set; }

    /// <summary>Set when delivery was given up after too many attempts. Needs an operator.</summary>
    public DateTime? DeadLetteredOnUtc { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    /// <summary>The earliest time the next attempt may start (exponential backoff after a failure).</summary>
    public DateTime NextAttemptOnUtc { get; set; }

    /// <summary>Identifies the relay that holds the message while it publishes it.</summary>
    public Guid? LockId { get; set; }

    public DateTime? LockedUntilUtc { get; set; }

    public static OutboxMessage From(IntegrationEvent @event, IntegrationEventRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(registry);

        return new OutboxMessage
        {
            Id = @event.EventId,
            Name = registry.GetName(@event.GetType()),
            PartitionKey = @event.GetPartitionKey(),
            Payload = IntegrationEventSerializer.Serialize(@event),
            OccurredOnUtc = @event.OccurredOnUtc,
            NextAttemptOnUtc = @event.OccurredOnUtc,
        };
    }
}
