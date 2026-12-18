using System.Globalization;
using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Screening;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.EventStore.EventStoreDB.Infrastructure;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>
/// KYC.Worker's screening-results path against a real EventStoreDB and database: the message goes through the real
/// dispatcher, the inbox filter (its transaction), the handler and the event-sourced unit of work. There is no shared
/// transaction (ADR 0006): the decision is appended to the customer's stream, then the inbox mark commits; a redelivery
/// after a crash between the two is absorbed by the idempotent transitions. Run once per write provider.
/// </summary>
[Trait("Category", "Integration")]
public abstract class ScreeningResultsTests(IWriteStoreFixture sql, EventStoreDbFixture eventStore)
{
    private const string Consumer = "kyc-screening";

    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(sql.Settings).AddInMemoryCollection(eventStore.Settings).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddMediator(typeof(RecordingCreatedHandler).Assembly);
        services.AddSingleton<DispatchedEvents>();
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(KycTopics).Assembly)
            .AddInbox<ApplicationDbContext>()
            .AddHandler<CustomerClearedIntegrationEvent, ScreeningResultHandler>()
            .AddHandler<CustomerFlaggedIntegrationEvent, ScreeningResultHandler>());
        services.AddEventStoreInfrastructureServices(configuration);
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

    private static async Task<Customer> LoadAsync(ServiceProvider provider, Guid id)
    {
        await using var scope = provider.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdIncludingDeletedAsync(id))!;
    }

    /// <summary>The event types of the customer's stream, oldest first.</summary>
    private static async Task<List<string>> StreamEventTypesAsync(ServiceProvider provider, Guid id) =>
        (await provider.GetRequiredService<IEventStreamStore>().ReadStreamAsync(CustomerStreams.Customer(id), default))
        .Select(e => e.EventType).ToList();

    private async Task<int> InboxRowsAsync(Guid eventId)
    {
        await using var context = sql.CreateContext();
        return await context.Set<InboxMessage>().CountAsync(m => m.EventId == eventId && m.Consumer == Consumer);
    }

    [Fact]
    public async Task Cleared_verifies_the_customer_and_appends_the_verified_event_then_marks_the_inbox()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        var cleared = new CustomerClearedIntegrationEvent(Guid.NewGuid(), id);

        var outcome = await DeliverAsync(provider, cleared, id);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        Assert.Equal(KYCStatus.Verified, (await LoadAsync(provider, id)).Status);
        Assert.Equal(["CustomerCreatedDomainEvent", "CustomerVerifiedDomainEvent"], await StreamEventTypesAsync(provider, id));
        Assert.Equal(1, await InboxRowsAsync(cleared.EventId));
    }

    [Fact]
    public async Task Flagged_rejects_the_customer_with_the_reason_and_appends_the_rejected_event()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);

        await DeliverAsync(provider, new CustomerFlaggedIntegrationEvent(Guid.NewGuid(), id, ScreeningReasons.SanctionsMatch), id);

        var customer = await LoadAsync(provider, id);
        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("Failed sanctions screening", customer.RejectionReason);
        Assert.Equal(1, (await StreamEventTypesAsync(provider, id)).Count(type => type == "CustomerRejectedDomainEvent"));
    }

    [Fact]
    public async Task A_redelivered_result_is_skipped_by_the_inbox()
    {
        using var provider = BuildProvider();
        var id = await RegisterAsync(provider);
        var cleared = new CustomerClearedIntegrationEvent(Guid.NewGuid(), id);

        await DeliverAsync(provider, cleared, id);
        await DeliverAsync(provider, cleared, id);

        Assert.Equal(1, (await StreamEventTypesAsync(provider, id)).Count(type => type == "CustomerVerifiedDomainEvent"));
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

        Assert.Equal(KYCStatus.Verified, (await LoadAsync(provider, id)).Status);
        Assert.DoesNotContain("CustomerRejectedDomainEvent", await StreamEventTypesAsync(provider, id));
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

        Assert.Equal(KYCStatus.Pending, (await LoadAsync(provider, id)).Status);
        Assert.DoesNotContain("CustomerVerifiedDomainEvent", await StreamEventTypesAsync(provider, id));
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
public sealed class PostgresScreeningResultsTests(PostgresFixture postgres, EventStoreDbFixture eventStore)
    : ScreeningResultsTests(postgres, eventStore), IClassFixture<PostgresFixture>, IClassFixture<EventStoreDbFixture>;

[Trait("Category", "Integration")]
public sealed class SqlServerScreeningResultsTests(SqlServerFixture sql, EventStoreDbFixture eventStore)
    : ScreeningResultsTests(sql, eventStore), IClassFixture<SqlServerFixture>, IClassFixture<EventStoreDbFixture>;
