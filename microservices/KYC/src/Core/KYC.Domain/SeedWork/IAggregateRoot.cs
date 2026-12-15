namespace KYC.Domain.SeedWork;

/// <summary>
/// An aggregate root: the only entry point into a cluster of objects that change together and are saved together.
/// Infrastructure uses this to collect the events an aggregate raised while it was saved.
/// </summary>
public interface IAggregateRoot
{
    /// <summary>The events raised since the aggregate was loaded or last cleared.</summary>
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }

    /// <summary>Forgets the raised events. Called once they have been committed and dispatched.</summary>
    void ClearDomainEvents();
}
