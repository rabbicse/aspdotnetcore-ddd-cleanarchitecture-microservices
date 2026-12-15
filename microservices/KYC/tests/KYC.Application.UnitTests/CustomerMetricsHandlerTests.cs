using KYC.Application.Abstractions;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.Events;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.ValueObjects;
using NSubstitute;

namespace KYC.Application.UnitTests;

public class CustomerMetricsHandlerTests
{
    private readonly IKycMetrics _metrics = Substitute.For<IKycMetrics>();
    private readonly TimeProvider _clock = new FixedTimeProvider(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Each_committed_lifecycle_event_is_counted_once()
    {
        var customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock);
        customer.Verify(_clock);
        var handler = new CustomerMetricsHandler(_metrics);

        foreach (var domainEvent in customer.DomainEvents)
        {
            switch (domainEvent)
            {
                case CustomerCreatedDomainEvent created:
                    await handler.Handle(new DomainEventNotification<CustomerCreatedDomainEvent>(created), default);
                    break;
                case CustomerVerifiedDomainEvent verified:
                    await handler.Handle(new DomainEventNotification<CustomerVerifiedDomainEvent>(verified), default);
                    break;
            }
        }

        _metrics.Received(1).CustomerRegistered();
        _metrics.Received(1).CustomerVerified();
        _metrics.DidNotReceive().CustomerRejected();
    }

    [Fact]
    public async Task A_rejection_is_counted()
    {
        var customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock);
        customer.Reject("documents unreadable", _clock);
        var rejected = customer.DomainEvents.OfType<CustomerRejectedDomainEvent>().Single();

        await new CustomerMetricsHandler(_metrics).Handle(new DomainEventNotification<CustomerRejectedDomainEvent>(rejected), default);

        _metrics.Received(1).CustomerRejected();
    }
}
