namespace KYC.Domain.SeedWork;

/// <summary>Base record for domain events.</summary>
/// <param name="AggregateId">The aggregate the event belongs to.</param>
/// <param name="OccurredOn">When the event happened (UTC). Supplied by the aggregate from its clock.</param>
public abstract record DomainEvent(Guid AggregateId, DateTime OccurredOn) : IDomainEvent
{
    /// <inheritdoc />
    public Guid EventId { get; init; } = Guid.NewGuid();

    /// <inheritdoc />
    public string MessageType => GetType().Name;
}
