using Mehedi.Core.SharedKernel;
using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

public class SeedWorkTests
{
    private sealed class Amount(long minorUnits, string currency) : ValueObject
    {
        protected override IEnumerable<object> GetEqualityComponents()
        {
            yield return minorUnits;
            yield return currency;
        }
    }

    // OccurredOn comes from the aggregate's clock (TimeProvider), not the event's default.
    private sealed record SomethingHappened : BaseDomainEvent
    {
        public SomethingHappened(Guid aggregateId, DateTime occurredOn)
            : base(nameof(SomethingHappened), aggregateId.ToString()) => OccurredOn = occurredOn;
    }

    private sealed class Thing : AggregateRoot<Guid>
    {
        public Thing(Guid id) : base(id) { }

        public void DoSomething(DateTime now) => AddDomainEvent(new SomethingHappened(Id, now));

        protected override Guid GenerateNewId() => Guid.NewGuid();
    }

    [Fact]
    public void Value_objects_with_the_same_components_are_equal()
    {
        Assert.Equal(new Amount(100, "BDT"), new Amount(100, "BDT"));
        Assert.NotEqual(new Amount(100, "BDT"), new Amount(101, "BDT"));
        Assert.Equal(new Amount(100, "BDT").GetHashCode(), new Amount(100, "BDT").GetHashCode());
    }

    [Fact]
    public void Aggregates_are_equal_by_id()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new Thing(id), new Thing(id));
        Assert.True(new Thing(id) == new Thing(id));
        Assert.NotEqual(new Thing(id), new Thing(Guid.NewGuid()));
    }

    [Fact]
    public void An_aggregate_collects_its_events_until_they_are_cleared()
    {
        var thing = new Thing(Guid.NewGuid());
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        thing.DoSomething(now);
        thing.DoSomething(now);

        Assert.Equal(2, thing.DomainEvents.Count());
        Assert.All(thing.DomainEvents, e =>
        {
            var happened = Assert.IsType<SomethingHappened>(e);
            Assert.Equal(thing.Id.ToString(), happened.AggregateId);
            Assert.Equal(now, happened.OccurredOn);
        });

        thing.ClearDomainEvents();

        Assert.Empty(thing.DomainEvents);
    }
}
