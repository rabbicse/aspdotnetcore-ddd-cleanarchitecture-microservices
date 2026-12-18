using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Partners.Application;
using Partners.Application.IntegrationEvents;
using Partners.Application.IntegrationEvents.Consumed;
using Partners.Domain.BankPayments;
using Partners.Infrastructure.Persistence;

namespace Partners.Infrastructure.IntegrationTests;

/// <summary>The migrated schema on real PostgreSQL, and requests round-tripping through the inbox and the outbox.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresGroup.Name)]
public sealed class PartnersPostgresTests(PostgresFixture database) : IAsyncLifetime
{
    private ServiceProvider _services = null!;

    public Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PartnersConnection"] = database.ConnectionString,
            ["Messaging:Outbox:RelayEnabled"] = "false",
            ["Messaging:Consumer:Enabled"] = "false",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero)));
        services.AddApplications();
        services.AddPartnersInfrastructureServices(configuration);
        services.AddPartnersConsumers(configuration);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => _services.DisposeAsync().AsTask();

    [Fact]
    public async Task The_migrations_create_both_fakes_tables_and_the_outbox_and_inbox()
    {
        await using var dbContext = database.CreateDbContext();

        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await dbContext.BankPayments.CountAsync(p => p.Id == Guid.Empty));
        Assert.Equal(0, await dbContext.CardCharges.CountAsync(c => c.Id == Guid.Empty));
        Assert.Equal(0, await dbContext.Set<OutboxMessage>().CountAsync(m => m.Id == Guid.Empty));
        Assert.Equal(0, await dbContext.Set<InboxMessage>().CountAsync(m => m.EventId == Guid.Empty));
    }

    [Fact]
    public async Task A_bank_request_round_trips_through_the_inbox_and_the_outbox_and_a_retry_re_sends_the_answer()
    {
        var payoutId = Guid.NewGuid();
        var first = new BankPaymentRequestedIntegrationEvent(payoutId, 1, 30_000, "BDT", "OK-pg");
        var retry = new BankPaymentRequestedIntegrationEvent(payoutId, 2, 30_000, "BDT", "OK-pg");

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(first));
        await using (var dbContext = database.CreateDbContext())
        {
            // The relay published it.
            await dbContext.Set<OutboxMessage>().Where(m => m.Key == payoutId.ToString())
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.PublishedOnUtc, DateTime.UtcNow));
        }

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(retry));
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(retry)); // a redelivery: dropped by the inbox

        await using var check = database.CreateDbContext();
        var payment = await check.BankPayments.AsNoTracking().SingleAsync(p => p.Id == payoutId);
        Assert.Equal((2, BankPaymentOutcome.Accepted), (payment.Calls, payment.Outcome!.Value));
        var message = Assert.Single(await check.Set<OutboxMessage>().AsNoTracking().Where(m => m.Key == payoutId.ToString()).ToListAsync());
        Assert.Equal(StableEventId.For(Names.BankPaymentAccepted, payoutId), message.Id);
        Assert.Null(message.PublishedOnUtc); // re-armed for the relay
        Assert.Equal(2, await check.Set<InboxMessage>().CountAsync(m => m.EventId == first.EventId || m.EventId == retry.EventId));
    }

    private Task<DispatchOutcome> DispatchAsync(IntegrationEvent @event)
    {
        var serializer = _services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            PartnersTopics.BankPaymentRequests,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = "payout.bank-payment-requested.v1" });
        return _services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "partners", CancellationToken.None);
    }
}
