namespace KYC.Domain.SeedWork;

/// <summary>
/// An aggregate root: the only entry point into a cluster of objects that change together and are saved together.
/// Infrastructure uses this to collect the events an aggregate raised and append them to its stream.
/// </summary>
public interface IAggregateRoot
{
    /// <summary>The events raised since the aggregate was loaded or last stored.</summary>
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }

    /// <summary>
    /// The revision of the aggregate's last stored event (0 for the first), or -1 for an aggregate nothing has been
    /// stored for. The store appends the <see cref="DomainEvents"/> expecting this revision.
    /// </summary>
    long Version { get; }

    /// <summary>Forgets the raised events without storing them.</summary>
    void ClearDomainEvents();

    /// <summary>The raised events were stored: <see cref="Version"/> moves past them and they are forgotten.</summary>
    void MarkCommitted();
}
