using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class CustomerAnalyticsProjectionTests
{
    private readonly SettableClock _clock = new(AnalyticsTestData.RegisteredAt);

    private static (CustomerAnalyticsProjection Projection, AnalyticsEventBuffer Buffer) Create(int capacity = 100)
    {
        var buffer = new AnalyticsEventBuffer(Options.Create(new AnalyticsOptions { BufferCapacity = capacity }));
        return (new CustomerAnalyticsProjection(buffer, NullLogger<CustomerAnalyticsProjection>.Instance), buffer);
    }

    [Fact]
    public async Task Each_lifecycle_event_is_queued_as_one_row_in_order()
    {
        var (projection, buffer) = Create();
        var customer = AnalyticsTestData.Register(_clock);
        AnalyticsTestData.Rename(customer, "Augusta", _clock);
        customer.Reject("Blurred document", _clock);
        AnalyticsTestData.Rename(customer, "Ada", _clock);
        customer.Verify(_clock);
        customer.Delete(_clock);

        foreach (var domainEvent in customer.DomainEvents)
        {
            switch (domainEvent)
            {
                case CustomerCreatedDomainEvent e: await projection.Handle(new DomainEventNotification<CustomerCreatedDomainEvent>(e), default); break;
                case CustomerUpdatedDomainEvent e: await projection.Handle(new DomainEventNotification<CustomerUpdatedDomainEvent>(e), default); break;
                case CustomerRejectedDomainEvent e: await projection.Handle(new DomainEventNotification<CustomerRejectedDomainEvent>(e), default); break;
                case CustomerVerifiedDomainEvent e: await projection.Handle(new DomainEventNotification<CustomerVerifiedDomainEvent>(e), default); break;
                case CustomerDeletedDomainEvent e: await projection.Handle(new DomainEventNotification<CustomerDeletedDomainEvent>(e), default); break;
            }
        }

        var types = new List<string>();
        while (buffer.Reader.TryRead(out var row))
        {
            Assert.Equal(customer.Id, row.CustomerId);
            types.Add(row.EventType);
        }

        Assert.Equal(["Created", "Updated", "Rejected", "Updated", "Verified", "Deleted"], types);
    }

    [Fact]
    public async Task A_full_buffer_drops_the_row_without_failing_the_request()
    {
        var (projection, buffer) = Create(capacity: 1);
        var first = AnalyticsTestData.Register(_clock);
        var second = AnalyticsTestData.Register(_clock);

        await projection.Handle(new DomainEventNotification<CustomerCreatedDomainEvent>(
            first.DomainEvents.OfType<CustomerCreatedDomainEvent>().Single()), default);
        var exception = await Record.ExceptionAsync(() => projection.Handle(new DomainEventNotification<CustomerCreatedDomainEvent>(
            second.DomainEvents.OfType<CustomerCreatedDomainEvent>().Single()), default));

        Assert.Null(exception);
        Assert.Equal(1, buffer.Count);
    }
}
