using System.Linq.Expressions;
using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Read.Mongo.Infrastructure.EventHandlers;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests;

public class CustomerEventHandlerTests
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));
    private static readonly DateOnly Dob = new(1990, 5, 17);

    private readonly IReadDbContext _readDb = Substitute.For<IReadDbContext>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly CustomerEventHandler _handler;

    public CustomerEventHandlerTests() =>
        _handler = new CustomerEventHandler(_readDb, _cache, NullLogger<CustomerEventHandler>.Instance);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Customer NewCustomer() =>
        Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(Dob, Clock), Address.Empty, Clock);

    private static DomainEventNotification<TEvent> Notify<TEvent>(Customer customer) where TEvent : IDomainEvent =>
        new(customer.DomainEvents.OfType<TEvent>().Last());

    private static DomainEventNotification<CustomerCreatedDomainEvent> Created(Customer customer) =>
        Notify<CustomerCreatedDomainEvent>(customer);

    private static CustomerQueryModel Projected(Customer customer) =>
        CustomerEventHandler.ToQueryModel(customer.DomainEvents.OfType<CustomerBaseDomainEvent>().Last());

    #region Created and updated
    [Fact]
    public async Task A_registered_customer_is_projected_as_pending()
    {
        var customer = NewCustomer();

        await _handler.Handle(Created(customer), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model =>
                model.Id == customer.Id &&
                model.FirstName == "Ada" &&
                model.LastName == "Lovelace" &&
                model.Status == "Pending" &&
                model.RejectionReason == null),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task The_date_of_birth_is_stored_as_midnight_utc_so_no_time_zone_can_shift_the_day()
    {
        var customer = NewCustomer();

        await _handler.Handle(Created(customer), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.Dob == new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc)),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task The_upsert_filter_matches_on_the_customer_id()
    {
        var customer = NewCustomer();
        Expression<Func<CustomerQueryModel, bool>>? capturedFilter = null;
        _ = _readDb.UpsertAsync(
            Arg.Any<CustomerQueryModel>(),
            Arg.Do<Expression<Func<CustomerQueryModel, bool>>>(filter => capturedFilter = filter));

        await _handler.Handle(Created(customer), CancellationToken.None);

        Assert.NotNull(capturedFilter);
        var filter = capturedFilter.Compile();
        Assert.True(filter(Projected(customer)));
        Assert.False(filter(new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", new DateTime(1990, 5, 17))));
    }

    [Fact]
    public async Task An_update_replaces_the_projected_details_and_resets_the_status()
    {
        var customer = NewCustomer();
        customer.Verify(Clock);
        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), DateOfBirth.Create(Dob, Clock), null, Clock);

        await _handler.Handle(Notify<CustomerUpdatedDomainEvent>(customer), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.FirstName == "Grace" && model.Status == "Pending"),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task The_cached_list_and_the_cached_customer_are_invalidated()
    {
        var customer = NewCustomer();

        await _handler.Handle(Created(customer), CancellationToken.None);

        await _cache.Received(1).RemoveAsync(
            GetAllCustomerQueryHandler.CacheKey,
            GetCustomerByIdQueryHandler.CacheKeyFor(customer.Id));
    }
    #endregion

    #region Verification and deletion
    [Fact]
    public async Task A_verification_updates_the_projected_status()
    {
        var customer = NewCustomer();
        _readDb.GetByIdAsync<CustomerQueryModel, Guid>(customer.Id).Returns(Projected(customer));
        customer.Verify(Clock);

        await _handler.Handle(Notify<CustomerVerifiedDomainEvent>(customer), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model =>
                model.Id == customer.Id && model.FirstName == "Ada" && model.Status == "Verified"),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
        await _cache.Received(1).RemoveAsync(
            GetAllCustomerQueryHandler.CacheKey,
            GetCustomerByIdQueryHandler.CacheKeyFor(customer.Id));
    }

    [Fact]
    public async Task A_rejection_projects_the_status_and_the_reason()
    {
        var customer = NewCustomer();
        _readDb.GetByIdAsync<CustomerQueryModel, Guid>(customer.Id).Returns(Projected(customer));
        customer.Reject("Documents do not match", Clock);

        await _handler.Handle(Notify<CustomerRejectedDomainEvent>(customer), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model =>
                model.Status == "Rejected" && model.RejectionReason == "Documents do not match"),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task A_status_change_for_a_customer_missing_from_the_read_model_is_skipped_without_failing()
    {
        var customer = NewCustomer();
        _readDb.GetByIdAsync<CustomerQueryModel, Guid>(customer.Id).Returns((CustomerQueryModel?)null);
        customer.Verify(Clock);

        var exception = await Record.ExceptionAsync(
            () => _handler.Handle(Notify<CustomerVerifiedDomainEvent>(customer), CancellationToken.None));

        Assert.Null(exception);
        await _readDb.DidNotReceiveWithAnyArgs().UpsertAsync(
            default(CustomerQueryModel)!, default(Expression<Func<CustomerQueryModel, bool>>)!);
    }

    [Fact]
    public async Task A_deleted_customer_is_removed_from_the_read_model()
    {
        var customer = NewCustomer();
        customer.Delete(Clock);

        await _handler.Handle(Notify<CustomerDeletedDomainEvent>(customer), CancellationToken.None);

        await _readDb.Received(1).DeleteAsync(Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
        await _cache.Received(1).RemoveAsync(
            GetAllCustomerQueryHandler.CacheKey,
            GetCustomerByIdQueryHandler.CacheKeyFor(customer.Id));
    }
    #endregion

    #region Failures
    [Fact]
    public async Task A_projection_failure_is_swallowed_and_the_cache_is_left_alone()
    {
        _readDb.UpsertAsync(
                Arg.Any<CustomerQueryModel>(),
                Arg.Any<Expression<Func<CustomerQueryModel, bool>>>())
            .ThrowsAsync(new TimeoutException("mongo is down"));

        var exception = await Record.ExceptionAsync(
            () => _handler.Handle(Created(NewCustomer()), CancellationToken.None));

        Assert.Null(exception);
        await _cache.DidNotReceiveWithAnyArgs().RemoveAsync();
    }
    #endregion
}

