using System.Reflection;
using KYC.Application.Abstractions;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using Mehedi.EventBus;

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

        var outgoing = _mapper.Map(domainEvent);
        var integrationEvent = Assert.IsType<CustomerCreatedIntegrationEvent>(outgoing?.Event);

        Assert.Equal(customer.Id, integrationEvent.CustomerId);
        Assert.Equal("Ada", integrationEvent.FirstName);
        Assert.Equal("Lovelace", integrationEvent.LastName);
        Assert.Equal("Pending", integrationEvent.Status);
        Assert.Equal(domainEvent.EventId, integrationEvent.EventId);
        Assert.Equal(domainEvent.OccurredOn, integrationEvent.OccurredOnUtc);
        Assert.Equal(KycTopics.Customers, outgoing!.Topic);
        Assert.Equal(customer.Id.ToString(), outgoing.Key);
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

        Assert.IsType<CustomerVerifiedIntegrationEvent>(verified?.Event);
        Assert.Equal("King", Assert.IsType<CustomerUpdatedIntegrationEvent>(updated?.Event).LastName);
        Assert.IsType<CustomerRejectedIntegrationEvent>(rejected?.Event);
        Assert.IsType<CustomerDeletedIntegrationEvent>(deleted?.Event);
        Assert.All(new[] { verified, updated, rejected, deleted }, e =>
        {
            Assert.Equal(KycTopics.Customers, e!.Topic);
            Assert.Equal(customer.Id.ToString(), e.Key);
        });
    }

    [Fact]
    public void An_uploaded_document_is_announced_with_ids_and_kind_only()
    {
        var customer = NewCustomer();
        var document = customer.RequestDocumentUpload(Domain.Enums.DocumentKind.Selfie, "image/png", 10, Clock);
        var requested = _mapper.Map(Last(customer));
        customer.CompleteDocumentUpload(document.Id, 10, "image/png", Clock);
        var domainEvent = (CustomerDocumentUploadedDomainEvent)Last(customer);

        var outgoing = _mapper.Map(domainEvent);

        Assert.Null(requested);
        var uploaded = Assert.IsType<CustomerDocumentUploadedIntegrationEvent>(outgoing?.Event);
        Assert.Equal(customer.Id, uploaded.CustomerId);
        Assert.Equal(document.Id, uploaded.DocumentId);
        Assert.Equal("Selfie", uploaded.Kind);
        Assert.Equal(domainEvent.EventId, uploaded.EventId);
        Assert.Equal(KycTopics.Customers, outgoing!.Topic);
        Assert.Equal(customer.Id.ToString(), outgoing.Key);
    }

    [Fact]
    public void Verified_carries_the_owner_so_wallet_can_tie_the_wallet_to_its_user()
    {
        var owned = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock), null, Clock,
            ownerId: "chabi-user-1");
        owned.Verify(Clock);
        var unowned = NewCustomer();
        unowned.Verify(Clock);

        var ownedEvent = Assert.IsType<CustomerVerifiedIntegrationEvent>(_mapper.Map(Last(owned))?.Event);
        var unownedEvent = Assert.IsType<CustomerVerifiedIntegrationEvent>(_mapper.Map(Last(unowned))?.Event);

        Assert.Equal("chabi-user-1", ownedEvent.OwnerId);
        Assert.Null(unownedEvent.OwnerId);
    }

    [Fact]
    public void Only_customer_verified_carries_the_owner_id()
    {
        var carriers = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .Where(type => type.GetProperty("OwnerId") is not null)
            .ToList();

        Assert.Equal([typeof(CustomerVerifiedIntegrationEvent)], carriers);
    }

    [Fact]
    public void Personal_data_never_leaves_KYC()
    {
        // Document metadata stays in KYC too: other services learn that a document exists, never what is in it.
        var forbidden = new[] { "Dob", "DateOfBirth", "Address", "Reason", "RejectionReason", "ContentType", "Size", "Url" };

        var leaks = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => forbidden.Contains(property.Name))
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void Every_integration_event_kyc_publishes_has_a_versioned_kyc_wire_name()
    {
        var events = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(CustomerIntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();

        Assert.Equal(6, events.Count);
        Assert.All(events, type =>
            Assert.Matches(@"^kyc\.[a-z-]+\.v\d+$", type.GetCustomAttribute<EventNameAttribute>()?.Name ?? string.Empty));
    }

    [Fact]
    public void The_only_other_events_are_the_screening_results_kyc_consumes()
    {
        var consumed = typeof(CustomerIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract
                           && !typeof(CustomerIntegrationEvent).IsAssignableFrom(type))
            .Select(type => type.GetCustomAttribute<EventNameAttribute>()?.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["screening.customer-cleared.v1", "screening.customer-flagged.v1"], consumed);
    }
}
