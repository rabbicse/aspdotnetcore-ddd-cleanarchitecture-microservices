using System.Linq.Expressions;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Infrastructure.UnitTests.Analytics;
using KYC.Read.Mongo.Infrastructure.Projections;
using Mehedi.Application.SharedKernel.Persistence;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests.Projections;

public class MongoCustomerProjectionTests
{
    private readonly SettableClock _clock = new(AnalyticsTestData.RegisteredAt);
    private readonly IReadDbContext _readDb = Substitute.For<IReadDbContext>();
    private readonly MongoCustomerProjection _projection;

    public MongoCustomerProjectionTests() => _projection = new MongoCustomerProjection(_readDb);

    private Task ProjectLastAsync(KYC.Domain.Aggregates.CustomerAggregate.Customer customer) =>
        _projection.ProjectAsync(AnalyticsTestData.Context(customer, customer.DomainEvents.Last()), CancellationToken.None);

    [Fact]
    public async Task A_registered_customer_is_upserted_as_pending()
    {
        var customer = AnalyticsTestData.Register(_clock);

        await ProjectLastAsync(customer);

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
        var customer = AnalyticsTestData.Register(_clock);

        await ProjectLastAsync(customer);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.Dob == new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc)),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task The_upsert_filter_matches_on_the_customer_id()
    {
        var customer = AnalyticsTestData.Register(_clock);
        Expression<Func<CustomerQueryModel, bool>>? filter = null;
        await _readDb.UpsertAsync(Arg.Any<CustomerQueryModel>(), Arg.Do<Expression<Func<CustomerQueryModel, bool>>>(f => filter = f));

        await ProjectLastAsync(customer);

        var matches = filter!.Compile();
        Assert.True(matches(new CustomerQueryModel(customer.Id, "x", "y", DateTime.UtcNow)));
        Assert.False(matches(new CustomerQueryModel(Guid.NewGuid(), "x", "y", DateTime.UtcNow)));
    }

    [Fact]
    public async Task A_rejection_projects_the_current_status_and_reason()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Reject("Document expired", _clock);

        await ProjectLastAsync(customer);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.Status == "Rejected" && model.RejectionReason == "Document expired"),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task An_older_event_still_writes_the_current_state()
    {
        // Events can arrive late or twice; the projection writes what the write model holds now.
        var customer = AnalyticsTestData.Register(_clock);
        var created = customer.DomainEvents.First();
        customer.Verify(_clock);

        await _projection.ProjectAsync(AnalyticsTestData.Context(customer, created), CancellationToken.None);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.Status == "Verified"),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task A_pending_customer_records_since_when_it_has_been_pending()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Verify(_clock);
        _clock.Now = AnalyticsTestData.RegisteredAt.AddHours(2);
        AnalyticsTestData.Rename(customer, "Augusta", _clock); // new details: Pending again, since now

        await ProjectLastAsync(customer);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model =>
                model.Status == "Pending" && model.PendingSince == AnalyticsTestData.RegisteredAt.AddHours(2).UtcDateTime),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task A_decided_customer_is_no_longer_pending_since_anything()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Reject("Document expired", _clock);

        await ProjectLastAsync(customer);

        await _readDb.Received(1).UpsertAsync(
            Arg.Is<CustomerQueryModel>(model => model.Status == "Rejected" && model.PendingSince == null),
            Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public void Pending_since_is_not_part_of_the_http_responses()
    {
        var model = new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", DateTime.UtcNow) { PendingSince = DateTime.UtcNow };

        var json = System.Text.Json.JsonSerializer.Serialize(model);

        Assert.DoesNotContain("PendingSince", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_deleted_customer_is_removed_from_the_read_model()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Delete(_clock);

        await ProjectLastAsync(customer);

        await _readDb.Received(1).DeleteAsync(Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
        await _readDb.DidNotReceiveWithAnyArgs().UpsertAsync<CustomerQueryModel>(default!, default!);
    }

    [Fact]
    public async Task A_customer_missing_from_the_write_model_is_removed_from_the_read_model()
    {
        var customer = AnalyticsTestData.Register(_clock);
        var context = AnalyticsTestData.Context(customer, customer.DomainEvents.Last()) with { Customer = null };

        await _projection.ProjectAsync(context, CancellationToken.None);

        await _readDb.Received(1).DeleteAsync(Arg.Any<Expression<Func<CustomerQueryModel, bool>>>());
    }

    [Fact]
    public async Task A_failure_propagates_so_the_message_is_retried()
    {
        var customer = AnalyticsTestData.Register(_clock);
        _readDb.UpsertAsync(Arg.Any<CustomerQueryModel>(), Arg.Any<Expression<Func<CustomerQueryModel, bool>>>())
            .ThrowsAsync(new TimeoutException("mongo down"));

        await Assert.ThrowsAsync<TimeoutException>(() => ProjectLastAsync(customer));
    }
}
