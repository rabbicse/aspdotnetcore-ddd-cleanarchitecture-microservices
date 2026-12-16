namespace Notification.Domain.SeedWork;

/// <summary>Base class for aggregate roots. Collects the domain events raised by the aggregate's behaviour.</summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IAggregateRoot where TId : IEquatable<TId>
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>Required by EF Core.</summary>
    protected AggregateRoot() { }

    protected AggregateRoot(TId id) : base(id) { }

    /// <inheritdoc />
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <inheritdoc />
    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <summary>Records that something happened. Dispatched (or staged in the outbox) when the aggregate is saved.</summary>
    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}
