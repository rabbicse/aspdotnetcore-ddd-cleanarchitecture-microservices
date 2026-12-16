using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

public class SeedWorkTests
{
    private sealed class Amount(long minorUnits, string currency) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return minorUnits;
            yield return currency;
        }
    }

    private sealed record SomethingHappened(Guid AggregateId, DateTime OccurredOn) : DomainEvent(AggregateId, OccurredOn);

    private sealed class Thing : AggregateRoot<Guid>
    {
        public Thing(Guid id) : base(id) { }

        public void DoSomething(DateTime now) => Raise(new SomethingHappened(Id, now));
    }

    [Fact]
    public void Value_objects_with_the_same_components_are_equal()
    {
        Assert.Equal(new Amount(100, "BDT"), new Amount(100, "BDT"));
        Assert.True(new Amount(100, "BDT") == new Amount(100, "BDT"));
        Assert.NotEqual(new Amount(100, "BDT"), new Amount(101, "BDT"));
        Assert.Equal(new Amount(100, "BDT").GetHashCode(), new Amount(100, "BDT").GetHashCode());
    }

    [Fact]
    public void Entities_are_equal_by_id()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new Thing(id), new Thing(id));
        Assert.NotEqual(new Thing(id), new Thing(Guid.NewGuid()));
    }

    [Fact]
    public void An_aggregate_collects_its_events_until_they_are_cleared()
    {
        var thing = new Thing(Guid.NewGuid());
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        thing.DoSomething(now);
        thing.DoSomething(now);

        Assert.Equal(2, thing.DomainEvents.Count);
        Assert.All(thing.DomainEvents, e => Assert.Equal(thing.Id, e.AggregateId));
        Assert.NotEqual(thing.DomainEvents.First().EventId, thing.DomainEvents.Last().EventId);

        thing.ClearDomainEvents();

        Assert.Empty(thing.DomainEvents);
    }
}
