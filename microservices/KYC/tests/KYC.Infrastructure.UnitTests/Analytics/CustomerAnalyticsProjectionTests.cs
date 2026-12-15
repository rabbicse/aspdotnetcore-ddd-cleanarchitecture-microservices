using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class CustomerAnalyticsProjectionTests
{
    private readonly SettableClock _clock = new(AnalyticsTestData.RegisteredAt);

    private static (AnalyticsCustomerProjection Projection, AnalyticsEventBuffer Buffer) Create(int capacity = 100)
    {
        var buffer = new AnalyticsEventBuffer(Options.Create(new AnalyticsOptions { BufferCapacity = capacity }));
        return (new AnalyticsCustomerProjection(buffer, NullLogger<AnalyticsCustomerProjection>.Instance), buffer);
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
            await projection.ProjectAsync(AnalyticsTestData.Context(customer, domainEvent), default);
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
    public async Task A_full_buffer_drops_the_row_without_failing_the_message()
    {
        var (projection, buffer) = Create(capacity: 1);
        var first = AnalyticsTestData.Register(_clock);
        var second = AnalyticsTestData.Register(_clock);

        await projection.ProjectAsync(
            AnalyticsTestData.Context(first, first.DomainEvents.OfType<CustomerCreatedDomainEvent>().Single()), default);
        var exception = await Record.ExceptionAsync(() => projection.ProjectAsync(
            AnalyticsTestData.Context(second, second.DomainEvents.OfType<CustomerCreatedDomainEvent>().Single()), default));

        Assert.Null(exception);
        Assert.Equal(1, buffer.Count);
    }
}
