using Accounting.Application.IntegrationEvents.Consumed;
using Accounting.Domain.Journal;
using Accounting.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Accounting.Worker.Tests;

/// <summary>Events through the real dispatcher and inbox (SQLite), as the Kafka consumer delivers them.</summary>
public class ConsumerTests(AccountingWorkerFactory factory) : IClassFixture<AccountingWorkerFactory>
{
    public static TheoryData<string, string, IntegrationEvent> Consumed => new()
    {
        { "wallet.events", "wallet.topped-up.v1", new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT", 100) },
        { "screening.requests", "wallet.transfer-screening-requested.v1", new TransferScreeningRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT") },
        { "wallet.events", "wallet.transfer-completed.v1", new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT") },
        { "wallet.events", "wallet.transfer-rejected.v1", new TransferRejectedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT", "recipient-flagged") },
        { "payout.requests", "wallet.payout-requested.v1", new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 100, "BDT") },
        { "wallet.events", "wallet.withdrawal-completed.v1", new WithdrawalCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT") },
        { "wallet.events", "wallet.withdrawal-failed.v1", new WithdrawalFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "BDT", "bank-declined") },
        { "payout.results", "payout.succeeded.v1", new PayoutSucceededIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 1) },
        { "payout.results", "payout.failed.v1", new PayoutFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 5, "attempts-exhausted") },
    };

    [Theory]
    [MemberData(nameof(Consumed))]
    public async Task Every_consumed_event_is_handled_and_recorded_once_in_the_inbox(string topic, string eventName, IntegrationEvent @event)
    {
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(topic, eventName, @event));
        await DispatchAsync(topic, eventName, @event); // a redelivery: skipped by the inbox

        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<AccountingDbContext>().Set<InboxMessage>();
        var recorded = Assert.Single(await inbox.AsNoTracking().Where(m => m.EventId == @event.EventId).ToListAsync());
        Assert.Equal(("accounting", eventName), (recorded.Consumer, recorded.EventName));
    }

    [Fact]
    public async Task A_top_up_posts_its_entry_with_the_event_as_source()
    {
        var e = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4_200, "BDT", 4_200);

        await DispatchAsync("wallet.events", "wallet.topped-up.v1", e);

        await using var scope = factory.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<AccountingDbContext>().JournalEntries.AsNoTracking()
            .Include(x => x.Lines).SingleAsync(x => x.SourceId == e.TopUpId);
        Assert.Equal((EntryKind.TopUp, 4_200L, e.EventId, 2), (entry.Kind, entry.Amount, entry.SourceEventId, entry.Lines.Count));
    }

    [Fact]
    public async Task Events_Accounting_does_not_post_from_are_skipped()
    {
        var outcome = await DispatchAsync("wallet.events", "wallet.opened.v1",
            new PayoutFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 1, "x"));

        Assert.Equal(DispatchOutcome.UnknownEvent, outcome);
    }

    [Fact]
    public void The_inbox_is_the_consume_filter_and_no_Kafka_consumer_runs_in_Testing()
    {
        using var scope = factory.Services.CreateScope();

        var filter = Assert.Single(scope.ServiceProvider.GetServices<IConsumeFilter>());
        Assert.StartsWith("InboxFilter", filter.GetType().Name, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service.GetType().Name == "KafkaConsumerService");
    }

    private Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "accounting", CancellationToken.None);
    }
}
