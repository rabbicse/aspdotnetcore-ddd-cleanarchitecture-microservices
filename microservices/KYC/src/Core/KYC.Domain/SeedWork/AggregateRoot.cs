namespace KYC.Domain.SeedWork;

/// <summary>
/// Base class for event-sourced aggregate roots. Every state change is an event: the aggregate's behaviour builds the
/// event and <see cref="Apply"/>s it, which changes the state (<see cref="Mutate"/>) and records the event as pending
/// until it is stored. Loading replays the stored events through the same <see cref="Mutate"/>.
/// </summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IAggregateRoot where TId : IEquatable<TId>
{
    /// <summary>The revision of a stream that does not exist yet: a new aggregate has stored nothing.</summary>
    public const long NewVersion = -1;

    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>For rehydration: the id is set by the first event.</summary>
    protected AggregateRoot() { }

    protected AggregateRoot(TId id) : base(id) { }

    /// <inheritdoc />
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <inheritdoc />
    public long Version { get; private set; } = NewVersion;

    /// <inheritdoc />
    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <inheritdoc />
    public void MarkCommitted()
    {
        Version += _domainEvents.Count;
        _domainEvents.Clear();
    }

    /// <summary>
    /// Replays stored events, oldest first, through <see cref="Mutate"/>. Nothing becomes pending; <see cref="Version"/>
    /// ends at the revision of the last one.
    /// </summary>
    protected void LoadFromHistory(IEnumerable<IDomainEvent> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        foreach (var domainEvent in history)
        {
            Mutate(domainEvent);
            Version++;
        }
    }

    /// <summary>Changes the state by <paramref name="domainEvent"/> and records it as pending.</summary>
    protected void Apply(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        Mutate(domainEvent);
        _domainEvents.Add(domainEvent);
    }

    /// <summary>The state change one event stands for. Must not validate or fail: the event already happened.</summary>
    protected virtual void Mutate(IDomainEvent domainEvent)
    {
    }

    /// <summary>Records that something happened without changing state through <see cref="Mutate"/>.</summary>
    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}
