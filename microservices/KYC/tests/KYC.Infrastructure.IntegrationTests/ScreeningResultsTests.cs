using System.Globalization;
using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Screening;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>
/// KYC.Worker's screening-results path against a real database: the message goes through the real dispatcher, the
/// inbox filter (its transaction), the handler and the unit of work (which joins that transaction), so the customer's
/// new state, its outbox message and the inbox mark commit together. Run once per write provider.
/// </summary>
[Trait("Category", "Integration")]
public abstract class ScreeningResultsTests(IWriteStoreFixture sql)
{
    private const string Consumer = "kyc-screening";

    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(sql.Settings).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RecordingEventStore>();
        services.AddSingleton<IEventStoreRepository>(provider => provider.GetRequiredService<RecordingEventStore>());
        services.AddMediator(typeof(RecordingCreatedHandler).Assembly);
        services.AddSingleton<DispatchedEvents>();
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(KycTopics).Assembly)
            .AddInbox<ApplicationDbContext>()
            .AddHandler<CustomerClearedIntegrationEvent, ScreeningResultHandler>()
            .AddHandler<CustomerFlaggedIntegrationEvent, ScreeningResultHandler>());
        sql.AddWriteInfrastructure(services, configuration);

        return services.BuildServiceProvider();
    }

    private static async Task<Guid> RegisterAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var customer = Customer.Register(PersonName.Create("Ada", "Screened"),
            DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System), null, TimeProvider.System);
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return customer.Id;
    }

    /// <summary>Hands <paramref name="event"/> to the dispatcher as the Kafka consumer would: serialized, with headers.</summary>
    private static Task<DispatchOutcome> DeliverAsync(ServiceProvider provider, IntegrationEvent @event, Guid key)
    {
        var registry = provider.GetRequiredService<EventTypeRegistry>();
        var serializer = provider.GetRequiredService<IEventSerializer>();
        var headers = new Dictionary<string, string>
        {
            [EventHeaders.EventName] = registry.GetName(@event.GetType()),
            [EventHeaders.EventId] = @event.EventId.ToString(),
            [EventHeaders.OccurredOn] = @event.OccurredOnUtc.ToString("O", CultureInfo.InvariantCulture),
        };
        var message = new IncomingMessage(
            ScreeningTopics.Results, key.ToString(), serializer.Serialize(@event, @event.GetType()), headers);

        return provider.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, Consumer, CancellationToken.None);
    }

    private async Task<Customer> LoadAsync(Guid id)
    {
        await using var context = sql.CreateContext();
        return await context.Customers.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    private async Task<List<string>> OutboxEventNamesAsync(Guid id)
    {
        await using var context = sql.CreateContext();
        return await context.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == id.ToString()).Select(m => m.EventName).ToListAsync();
    }

    private async Task<int> InboxRowsAsync(Guid eventId)
    {
        await using var context = sql.CreateContext();
        return await context.Set<InboxMessage>().CountAsync(m => m.EventId == eventId && m.Consumer == Consumer);
    }

    [Fact]
    public async Task Cleared_verifies_the_customer_and_stages_the_verified_event_with_the_inbox_mark()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        var cleared = new CustomerClearedIntegrationEvent(Guid.NewGuid(), id);

        var outcome = await DeliverAsync(provider, cleared, id);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        Assert.Equal(KYCStatus.Verified, (await LoadAsync(id)).Status);
        Assert.Equal(1, (await OutboxEventNamesAsync(id)).Count(name => name == "kyc.customer-verified.v1"));
        Assert.Equal(1, await InboxRowsAsync(cleared.EventId));

        // Domain events went out after the inbox transaction committed (event store append).
        Assert.Contains(provider.GetRequiredService<RecordingEventStore>().Stored,
            e => e.AggregateId == id.ToString() && e.MessageType == "CustomerVerifiedDomainEvent");
    }

    [Fact]
    public async Task Flagged_rejects_the_customer_with_the_reason_and_stages_the_rejected_event()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);

        await DeliverAsync(provider, new CustomerFlaggedIntegrationEvent(Guid.NewGuid(), id, ScreeningReasons.SanctionsMatch), id);

        var customer = await LoadAsync(id);
        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("Failed sanctions screening", customer.RejectionReason);
        Assert.Equal(1, (await OutboxEventNamesAsync(id)).Count(name => name == "kyc.customer-rejected.v1"));
    }

    [Fact]
    public async Task A_redelivered_result_is_skipped_by_the_inbox()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        var cleared = new CustomerClearedIntegrationEvent(Guid.NewGuid(), id);

        await DeliverAsync(provider, cleared, id);
        await DeliverAsync(provider, cleared, id);

        Assert.Equal(1, (await OutboxEventNamesAsync(id)).Count(name => name == "kyc.customer-verified.v1"));
        Assert.Equal(1, await InboxRowsAsync(cleared.EventId));
    }

    [Fact]
    public async Task A_second_result_for_a_decided_customer_is_acknowledged_and_changes_nothing()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        await DeliverAsync(provider, new CustomerClearedIntegrationEvent(Guid.NewGuid(), id), id);
        var flagged = new CustomerFlaggedIntegrationEvent(Guid.NewGuid(), id, ScreeningReasons.SanctionsMatch);

        await DeliverAsync(provider, flagged, id);

        Assert.Equal(KYCStatus.Verified, (await LoadAsync(id)).Status);
        Assert.DoesNotContain("kyc.customer-rejected.v1", await OutboxEventNamesAsync(id));
        Assert.Equal(1, await InboxRowsAsync(flagged.EventId)); // acknowledged, not retried
    }

    [Fact]
    public async Task A_stale_result_about_replaced_details_is_acknowledged_and_changes_nothing()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        // The screening happened an hour ago, before the details now on file were submitted.
        var stale = new CustomerClearedIntegrationEvent(Guid.NewGuid(), id) { OccurredOnUtc = DateTime.UtcNow.AddHours(-1) };

        await DeliverAsync(provider, stale, id);

        Assert.Equal(KYCStatus.Pending, (await LoadAsync(id)).Status);
        Assert.DoesNotContain("kyc.customer-verified.v1", await OutboxEventNamesAsync(id));
        Assert.Equal(1, await InboxRowsAsync(stale.EventId));
    }

    [Fact]
    public async Task A_result_for_an_unknown_customer_is_acknowledged()
    {
        using var provider = BuildProvider();
        var unknown = Guid.NewGuid();
        var cleared = new CustomerClearedIntegrationEvent(Guid.NewGuid(), unknown);

        var outcome = await DeliverAsync(provider, cleared, unknown);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        Assert.Equal(1, await InboxRowsAsync(cleared.EventId));
    }
}

[Trait("Category", "Integration")]
public sealed class PostgresScreeningResultsTests(PostgresFixture postgres)
    : ScreeningResultsTests(postgres), IClassFixture<PostgresFixture>;

[Trait("Category", "Integration")]
public sealed class SqlServerScreeningResultsTests(SqlServerFixture sql)
    : ScreeningResultsTests(sql), IClassFixture<SqlServerFixture>;
