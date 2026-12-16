using Mehedi.Core.SharedKernel;

namespace Notification.Domain.SeedWork;

/// <summary>
/// Base class for aggregate roots, built on Mehedi.Core.SharedKernel: <see cref="BaseEntity{TKey}"/> holds the id and
/// the raised domain events (<c>AddDomainEvent</c>, <c>DomainEvents</c>, <c>ClearDomainEvents</c>), and
/// <see cref="IAggregateRoot"/> lets infrastructure collect those events when the aggregate is saved.
/// This class only adds what the package lacks: two aggregates of the same type are equal when their ids are equal.
/// </summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public abstract class AggregateRoot<TId> : BaseEntity<TId>, IAggregateRoot, IEquatable<AggregateRoot<TId>>
    where TId : IEquatable<TId>
{
    /// <summary>Required by EF Core. <see cref="BaseEntity{TKey}"/> assigns an id from <c>GenerateNewId</c>.</summary>
    protected AggregateRoot() { }

    protected AggregateRoot(TId id) : base(id) => ArgumentNullException.ThrowIfNull(id);

    public bool Equals(AggregateRoot<TId>? other) =>
        other is not null && other.GetType() == GetType() && Id.Equals(other.Id);

    public override bool Equals(object? obj) => Equals(obj as AggregateRoot<TId>);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);

    public static bool operator ==(AggregateRoot<TId>? left, AggregateRoot<TId>? right) => Equals(left, right);

    public static bool operator !=(AggregateRoot<TId>? left, AggregateRoot<TId>? right) => !Equals(left, right);
}
