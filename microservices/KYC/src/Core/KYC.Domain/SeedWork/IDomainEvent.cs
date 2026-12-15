namespace KYC.Domain.SeedWork;

/// <summary>
/// Something that happened in the domain, named in the past tense. Domain events are immutable facts.
/// </summary>
/// <remarks>
/// Deliberately a plain interface: the domain knows nothing about how events are delivered. The application
/// layer wraps them for its mediator, and the infrastructure appends them to the event store.
/// </remarks>
public interface IDomainEvent
{
    /// <summary>Unique id of this occurrence.</summary>
    Guid EventId { get; }

    /// <summary>The aggregate the event belongs to (the event store stream key).</summary>
    Guid AggregateId { get; }

    /// <summary>When the event happened, in UTC.</summary>
    DateTime OccurredOn { get; }

    /// <summary>The event's type name, used as the event type in the event store.</summary>
    string MessageType { get; }
}
