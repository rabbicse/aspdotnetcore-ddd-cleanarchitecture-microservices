using KYC.Domain.SeedWork;

namespace KYC.Domain.UnitTests;

/// <summary>Tests of the building blocks every aggregate relies on, using small test-only types.</summary>
public class SeedWorkTests
{
    private sealed class Widget(Guid id) : Entity<Guid>(id);

    private sealed class Gadget(Guid id) : Entity<Guid>(id);

    private sealed record Happened(Guid AggregateId, DateTime OccurredOn) : DomainEvent(AggregateId, OccurredOn);

    private sealed class Counter(Guid id) : AggregateRoot<Guid>(id)
    {
        public void Count(DateTime at) => Raise(new Happened(Id, at));

        public void RaiseNothing() => Raise(null!);
    }

    private sealed class Money(decimal amount, string currency) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return amount;
            yield return currency;
        }
    }

    private sealed class Percentage(decimal amount) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return amount;
        }
    }

    #region Entity
    [Fact]
    public void Entities_with_the_same_id_and_type_are_equal()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new Widget(id), new Widget(id));
        Assert.True(new Widget(id) == new Widget(id));
        Assert.Equal(new Widget(id).GetHashCode(), new Widget(id).GetHashCode());
    }

    [Fact]
    public void Entities_with_different_ids_are_not_equal()
    {
        Assert.NotEqual(new Widget(Guid.NewGuid()), new Widget(Guid.NewGuid()));
        Assert.True(new Widget(Guid.NewGuid()) != new Widget(Guid.NewGuid()));
    }

    [Fact]
    public void Entities_of_different_types_are_not_equal_even_with_the_same_id()
    {
        var id = Guid.NewGuid();

        Assert.False(new Widget(id).Equals((object)new Gadget(id)));
    }

    [Fact]
    public void An_entity_is_not_equal_to_null()
    {
        Assert.False(new Widget(Guid.NewGuid()).Equals(null));
        Assert.True(new Widget(Guid.NewGuid()) != null);
    }

    [Fact]
    public void An_entity_requires_an_id()
    {
        Assert.Throws<ArgumentNullException>(() => new NullIdEntity());
    }

    private sealed class NullIdEntity() : Entity<string>(null!);
    #endregion

    #region AggregateRoot
    [Fact]
    public void A_new_aggregate_has_no_events()
    {
        Assert.Empty(new Counter(Guid.NewGuid()).DomainEvents);
    }

    [Fact]
    public void Raised_events_are_kept_in_order()
    {
        var counter = new Counter(Guid.NewGuid());
        var first = new DateTime(2026, 1, 1);
        var second = new DateTime(2026, 1, 2);

        counter.Count(first);
        counter.Count(second);

        Assert.Equal([first, second], counter.DomainEvents.Select(e => e.OccurredOn));
    }

    [Fact]
    public void Clearing_forgets_the_events()
    {
        var counter = new Counter(Guid.NewGuid());
        counter.Count(DateTime.UtcNow);

        counter.ClearDomainEvents();

        Assert.Empty(counter.DomainEvents);
    }

    [Fact]
    public void A_null_event_cannot_be_raised()
    {
        Assert.Throws<ArgumentNullException>(() => new Counter(Guid.NewGuid()).RaiseNothing());
    }

    [Fact]
    public void An_aggregate_is_an_aggregate_root_for_the_infrastructure()
    {
        Assert.IsAssignableFrom<IAggregateRoot>(new Counter(Guid.NewGuid()));
    }
    #endregion

    #region DomainEvent
    [Fact]
    public void Every_event_has_its_own_id()
    {
        var aggregateId = Guid.NewGuid();
        var at = DateTime.UtcNow;

        Assert.NotEqual(new Happened(aggregateId, at).EventId, new Happened(aggregateId, at).EventId);
    }

    [Fact]
    public void An_event_knows_its_aggregate_time_and_type_name()
    {
        var aggregateId = Guid.NewGuid();
        var at = new DateTime(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

        var domainEvent = new Happened(aggregateId, at);

        Assert.Equal(aggregateId, domainEvent.AggregateId);
        Assert.Equal(at, domainEvent.OccurredOn);
        Assert.Equal(nameof(Happened), domainEvent.MessageType);
    }
    #endregion

    #region ValueObject
    [Fact]
    public void Value_objects_with_equal_components_are_equal()
    {
        Assert.Equal(new Money(10m, "BDT"), new Money(10m, "BDT"));
        Assert.True(new Money(10m, "BDT") == new Money(10m, "BDT"));
        Assert.Equal(new Money(10m, "BDT").GetHashCode(), new Money(10m, "BDT").GetHashCode());
    }

    [Fact]
    public void Value_objects_with_different_components_are_not_equal()
    {
        Assert.NotEqual(new Money(10m, "BDT"), new Money(10m, "USD"));
        Assert.True(new Money(10m, "BDT") != new Money(11m, "BDT"));
    }

    [Fact]
    public void Value_objects_of_different_types_are_not_equal()
    {
        Assert.False(new Percentage(10m).Equals((object)new Money(10m, "BDT")));
    }

    [Fact]
    public void A_value_object_is_not_equal_to_null()
    {
        Assert.False(new Money(10m, "BDT").Equals(null));
        Assert.True(new Money(10m, "BDT") != null);
        Assert.True((Money?)null == (Money?)null);
    }
    #endregion
}
