using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Search.Elasticsearch.Infrastructure.EventHandlers;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests;

public class CustomerSearchProjectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeProvider Clock = new FixedClock(Now);

    private readonly ICustomerSearchIndex _index = Substitute.For<ICustomerSearchIndex>();
    private readonly CustomerSearchProjection _projection;

    public CustomerSearchProjectionTests()
    {
        _projection = new CustomerSearchProjection(_index, NullLogger<CustomerSearchProjection>.Instance);
        _index.UpdateStatusAsync(default, default!, default, default).ReturnsForAnyArgs(true);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Customer NewCustomer(Address? address = null) =>
        Customer.Register(
            PersonName.Create("Ada", "Lovelace"),
            DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock),
            address ?? new Address("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH"),
            Clock);

    private static DomainEventNotification<TEvent> Last<TEvent>(Customer customer) where TEvent : IDomainEvent =>
        new(customer.DomainEvents.OfType<TEvent>().Last());

    [Fact]
    public async Task A_registered_customer_is_indexed_with_only_its_searchable_fields()
    {
        var customer = NewCustomer();

        await _projection.Handle(Last<CustomerCreatedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document =>
                document.Id == customer.Id.ToString() &&
                document.FirstName == "Ada" &&
                document.LastName == "Lovelace" &&
                document.FullName == "Ada Lovelace" &&
                document.Status == "Pending" &&
                document.City == "London" &&
                document.Country == "United Kingdom" &&
                document.UpdatedOn == Now.UtcDateTime),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_document_has_no_date_of_birth_street_state_or_zip_code()
    {
        var names = typeof(CustomerSearchDocument).GetProperties().Select(property => property.Name).ToList();

        Assert.DoesNotContain(names, name =>
            name.Contains("Dob", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Birth", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Street", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("State", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Zip", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_empty_address_is_indexed_without_city_or_country()
    {
        var customer = NewCustomer(Address.Empty);

        await _projection.Handle(Last<CustomerCreatedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document => document.City == null && document.Country == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Updated_details_replace_the_document()
    {
        var customer = NewCustomer();
        customer.UpdateDetails(PersonName.Create("Augusta", "King"), DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock), null, Clock);

        await _projection.Handle(Last<CustomerUpdatedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document => document.Id == customer.Id.ToString() && document.FullName == "Augusta King"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Verification_updates_only_the_status()
    {
        var customer = NewCustomer();
        customer.Verify(Clock);

        await _projection.Handle(Last<CustomerVerifiedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).UpdateStatusAsync(customer.Id, "Verified", Now.UtcDateTime, Arg.Any<CancellationToken>());
        await _index.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default);
    }

    [Fact]
    public async Task Rejection_updates_only_the_status_and_does_not_index_the_reason()
    {
        var customer = NewCustomer();
        customer.Reject("Document expired", Clock);

        await _projection.Handle(Last<CustomerRejectedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).UpdateStatusAsync(customer.Id, "Rejected", Now.UtcDateTime, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_status_change_for_a_customer_missing_from_the_index_is_tolerated()
    {
        var customer = NewCustomer();
        customer.Verify(Clock);
        _index.UpdateStatusAsync(default, default!, default, default).ReturnsForAnyArgs(false);

        await _projection.Handle(Last<CustomerVerifiedDomainEvent>(customer), CancellationToken.None);
    }

    [Fact]
    public async Task A_deleted_customer_is_removed_from_the_index()
    {
        var customer = NewCustomer();
        customer.Delete(Clock);

        await _projection.Handle(Last<CustomerDeletedDomainEvent>(customer), CancellationToken.None);

        await _index.Received(1).DeleteAsync(customer.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_index_failure_is_logged_and_swallowed_because_the_write_is_already_committed()
    {
        var customer = NewCustomer();
        _index.UpsertAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("Elasticsearch down"));

        var exception = await Record.ExceptionAsync(() =>
            _projection.Handle(Last<CustomerCreatedDomainEvent>(customer), CancellationToken.None));

        Assert.Null(exception);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var customer = NewCustomer();
        _index.UpsertAsync(default!, default).ThrowsAsyncForAnyArgs(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _projection.Handle(Last<CustomerCreatedDomainEvent>(customer), CancellationToken.None));
    }

    [Fact]
    public async Task Replaying_an_event_writes_the_same_document_again()
    {
        var customer = NewCustomer();
        var created = Last<CustomerCreatedDomainEvent>(customer);

        await _projection.Handle(created, CancellationToken.None);
        await _projection.Handle(created, CancellationToken.None);

        var documents = _index.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ICustomerSearchIndex.UpsertAsync))
            .Select(call => (CustomerSearchDocument)call.GetArguments()[0]!)
            .ToList();
        Assert.Equal(2, documents.Count);
        Assert.Equal(documents[0], documents[1]);
    }
}
