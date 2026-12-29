using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.ValueObjects;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.EventBus;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Application.UnitTests;

public class CustomerProjectionHandlerTests
{
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));

    private readonly ICustomerSnapshotReader _customers = Substitute.For<ICustomerSnapshotReader>();
    private readonly ICustomerProjection _first = Substitute.For<ICustomerProjection>();
    private readonly ICustomerProjection _second = Substitute.For<ICustomerProjection>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly CustomerProjectionHandler _handler;

    public CustomerProjectionHandlerTests() =>
        _handler = new CustomerProjectionHandler(_customers, [_first, _second], _cache, NullLogger<CustomerProjectionHandler>.Instance);

    private static Customer NewCustomer() => Customer.Register(
        PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock), Address.Empty, Clock);

    private static ConsumeContext ContextFor(IntegrationEvent @event) => new()
    {
        Message = new IncomingMessage(KycTopics.Customers, "key", ReadOnlyMemory<byte>.Empty, new Dictionary<string, string>()),
        ConsumerName = "kyc-projections",
        EventName = "kyc.customer-verified.v1",
        Event = @event,
        Services = Substitute.For<IServiceProvider>(),
    };

    [Fact]
    public async Task Every_projection_gets_the_customers_current_state_then_the_cache_is_invalidated()
    {
        var customer = NewCustomer();
        customer.Verify(Clock);
        _customers.GetAsync(customer.Id, Arg.Any<CancellationToken>()).Returns(CustomerSnapshot.From(customer));
        var @event = new CustomerVerifiedIntegrationEvent(customer.Id);

        await _handler.HandleAsync(@event, ContextFor(@event), CancellationToken.None);

        foreach (var projection in new[] { _first, _second })
        {
            await projection.Received(1).ProjectAsync(
                Arg.Is<CustomerProjectionContext>(c => c.Event == @event && c.Customer!.Status == "Verified" && !c.IsGone),
                Arg.Any<CancellationToken>());
        }

        await _cache.Received(1).RemoveAsync(
            GetAllCustomerQueryHandler.CacheKey, GetCustomerByIdQueryHandler.CacheKeyFor(customer.Id));
    }

    [Fact]
    public async Task A_customer_the_write_model_does_not_know_is_projected_as_gone()
    {
        var id = Guid.NewGuid();
        _customers.GetAsync(id, Arg.Any<CancellationToken>()).Returns((CustomerSnapshot?)null);
        var @event = new CustomerDeletedIntegrationEvent(id);

        await _handler.HandleAsync(@event, ContextFor(@event), CancellationToken.None);

        await _first.Received(1).ProjectAsync(Arg.Is<CustomerProjectionContext>(c => c.IsGone), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void A_soft_deleted_customer_is_gone()
    {
        var customer = NewCustomer();
        customer.Delete(Clock);

        Assert.True(new CustomerProjectionContext(new CustomerDeletedIntegrationEvent(customer.Id), CustomerSnapshot.From(customer)).IsGone);
    }

    [Fact]
    public async Task A_failing_projection_fails_the_message_and_still_invalidates_the_cache()
    {
        var customer = NewCustomer();
        _customers.GetAsync(customer.Id, Arg.Any<CancellationToken>()).Returns(CustomerSnapshot.From(customer));
        _first.ProjectAsync(Arg.Any<CustomerProjectionContext>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("read store down"));
        var @event = new CustomerCreatedIntegrationEvent(customer.Id, "Ada", "Lovelace", "Pending");

        await Assert.ThrowsAsync<TimeoutException>(() => _handler.HandleAsync(@event, ContextFor(@event), CancellationToken.None));

        await _second.DidNotReceiveWithAnyArgs().ProjectAsync(default!, default);
        // An earlier projection may already have changed what queries read; the retry might never succeed (dead letter).
        await _cache.Received(1).RemoveAsync(
            GetAllCustomerQueryHandler.CacheKey, GetCustomerByIdQueryHandler.CacheKeyFor(customer.Id));
    }

    [Fact]
    public async Task An_old_event_redelivered_late_with_another_event_id_projects_the_current_state_not_its_own()
    {
        // Created, then verified; the created event comes again afterwards (a relay republish, a rebalance).
        var customer = NewCustomer();
        customer.Verify(Clock);
        _customers.GetAsync(customer.Id, Arg.Any<CancellationToken>()).Returns(CustomerSnapshot.From(customer));
        var created = new CustomerCreatedIntegrationEvent(customer.Id, "Ada", "Lovelace", "Pending");
        var redelivered = new CustomerCreatedIntegrationEvent(customer.Id, "Ada", "Lovelace", "Pending");
        Assert.NotEqual(created.EventId, redelivered.EventId);

        await _handler.HandleAsync(created, ContextFor(created), CancellationToken.None);
        await _handler.HandleAsync(redelivered, ContextFor(redelivered), CancellationToken.None);

        // Both write the same, current state: projecting is an upsert of the snapshot, so repeats converge.
        await _first.Received(2).ProjectAsync(
            Arg.Is<CustomerProjectionContext>(c => c.Customer!.Status == "Verified"), Arg.Any<CancellationToken>());
        await _first.DidNotReceive().ProjectAsync(
            Arg.Is<CustomerProjectionContext>(c => c.Customer!.Status == "Pending"), Arg.Any<CancellationToken>());
    }
}
