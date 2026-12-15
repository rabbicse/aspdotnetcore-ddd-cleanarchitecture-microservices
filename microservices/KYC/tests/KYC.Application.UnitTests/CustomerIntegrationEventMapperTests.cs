using System.Reflection;
using KYC.Application.Abstractions;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Application.UnitTests;

public class CustomerIntegrationEventMapperTests
{
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly CustomerIntegrationEventMapper _mapper = new();

    private static Customer NewCustomer() => Customer.Register(
        PersonName.Create("Ada", "Lovelace"),
        DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock),
        new Address("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH"),
        Clock);

    private static IDomainEvent Last(Customer customer) => customer.DomainEvents.Last();

    [Fact]
    public void Registration_becomes_customer_created_with_the_same_id_and_time()
    {
        var customer = NewCustomer();
        var domainEvent = (CustomerCreatedDomainEvent)Last(customer);

        var integrationEvent = Assert.IsType<CustomerCreatedIntegrationEvent>(_mapper.Map(domainEvent));

        Assert.Equal(customer.Id, integrationEvent.CustomerId);
        Assert.Equal("Ada", integrationEvent.FirstName);
        Assert.Equal("Lovelace", integrationEvent.LastName);
        Assert.Equal("Pending", integrationEvent.Status);
        Assert.Equal(domainEvent.EventId, integrationEvent.EventId);
        Assert.Equal(domainEvent.OccurredOn, integrationEvent.OccurredOnUtc);
        Assert.Equal(customer.Id, integrationEvent.GetPartitionKey());
    }

    [Fact]
    public void Every_lifecycle_step_is_announced_keyed_by_the_customer()
    {
        var customer = NewCustomer();
        customer.Verify(Clock);
        var verified = _mapper.Map(Last(customer));
        customer.UpdateDetails(PersonName.Create("Ada", "King"), customer.DateOfBirth, customer.Address, Clock);
        var updated = _mapper.Map(Last(customer));
        customer.Reject("Document expired", Clock);
        var rejected = _mapper.Map(Last(customer));
        customer.Delete(Clock);
        var deleted = _mapper.Map(Last(customer));

        Assert.IsType<CustomerVerifiedIntegrationEvent>(verified);
        Assert.Equal("King", Assert.IsType<CustomerUpdatedIntegrationEvent>(updated).LastName);
        Assert.IsType<CustomerRejectedIntegrationEvent>(rejected);
        Assert.IsType<CustomerDeletedIntegrationEvent>(deleted);
        Assert.All(new[] { verified, updated, rejected, deleted }, e => Assert.Equal(customer.Id, e!.GetPartitionKey()));
    }

    [Fact]
    public void Personal_data_never_leaves_KYC()
    {
        var forbidden = new[] { "Dob", "DateOfBirth", "Address", "Reason", "RejectionReason" };

        var leaks = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => forbidden.Contains(property.Name))
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void Every_integration_event_has_a_versioned_kyc_wire_name()
    {
        var events = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();

        Assert.Equal(5, events.Count);
        Assert.All(events, type =>
            Assert.Matches(@"^kyc\.[a-z-]+\.v\d+$", type.GetCustomAttribute<IntegrationEventNameAttribute>()?.Name ?? string.Empty));
    }
}
