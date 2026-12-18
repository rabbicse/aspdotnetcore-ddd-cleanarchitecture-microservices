namespace KYC.Domain.SeedWork;

/// <summary>
/// Base class for entities: objects defined by their identity rather than their attributes.
/// Two entities of the same type are equal when their ids are equal.
/// </summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public abstract class Entity<TId> : IEquatable<Entity<TId>> where TId : IEquatable<TId>
{
    /// <summary>For entities rebuilt from stored events (see <see cref="RestoreId"/>). Not usable from domain code.</summary>
    protected Entity() => Id = default!;

    protected Entity(TId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
    }

    /// <summary>The identity of the entity. It never changes after creation.</summary>
    public TId Id { get; private set; }

    /// <summary>Sets the id of an entity rebuilt from its history (the first event names it). Not for domain logic.</summary>
    protected void RestoreId(TId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
    }

    public bool Equals(Entity<TId>? other) =>
        other is not null && other.GetType() == GetType() && Id.Equals(other.Id);

    public override bool Equals(object? obj) => Equals(obj as Entity<TId>);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);

    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) => Equals(left, right);

    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !Equals(left, right);
}
