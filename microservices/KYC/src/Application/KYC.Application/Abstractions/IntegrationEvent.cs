namespace KYC.Application.Abstractions;

/// <summary>
/// Base type of every integration event: a fact KYC announces to other services.
/// </summary>
/// <remarks>
/// An integration event is a public contract. On the wire it is identified by the name in its
/// <see cref="IntegrationEventNameAttribute"/>, never by its CLR type, so consumers need the name and the JSON shape,
/// not this assembly. Add properties freely; rename or remove one only under a new versioned name (<c>.v2</c>).
/// Events carry identifiers and the minimum data consumers need, never whole entities and never sensitive data.
/// </remarks>
public abstract record IntegrationEvent
{
    /// <summary>Unique id of this event. Consumers use it to ignore duplicates.</summary>
    public Guid EventId { get; init; } = Guid.NewGuid();

    /// <summary>When the fact happened, in UTC.</summary>
    public DateTime OccurredOnUtc { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Decides which Kafka partition the event goes to. Events with the same key are delivered in order,
    /// so return the id of the aggregate the event is about.
    /// </summary>
    public virtual Guid GetPartitionKey() => EventId;
}
