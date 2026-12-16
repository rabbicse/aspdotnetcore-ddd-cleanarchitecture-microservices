namespace Notification.Domain.SeedWork;

/// <summary>Something that happened in the domain, named in the past tense. Domain events are immutable facts.</summary>
/// <remarks>
/// Deliberately a plain interface: the domain knows nothing about how events are delivered. The infrastructure maps
/// them to integration events in the outbox.
/// </remarks>
public interface IDomainEvent
{
    /// <summary>Unique id of this occurrence.</summary>
    Guid EventId { get; }

    /// <summary>The aggregate the event belongs to.</summary>
    Guid AggregateId { get; }

    /// <summary>When the event happened, in UTC.</summary>
    DateTime OccurredOn { get; }
}
