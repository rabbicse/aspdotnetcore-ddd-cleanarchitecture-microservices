using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Infrastructure.Persistence;

namespace Payout.Worker.Tests;

public class MessagingTests(PayoutWorkerFactory factory) : IClassFixture<PayoutWorkerFactory>
{
    [Fact]
    public void The_consumed_events_have_handlers()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<PayoutRequestedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<BankPaymentAcceptedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<BankPaymentDeclinedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<BankPaymentUnavailableIntegrationEvent>>());
    }

    [Fact]
    public void The_inbox_is_the_consume_filter()
    {
        using var scope = factory.Services.CreateScope();

        var filter = Assert.Single(scope.ServiceProvider.GetServices<IConsumeFilter>());
        Assert.StartsWith("InboxFilter", filter.GetType().Name, StringComparison.Ordinal);
    }

    [Fact]
    public void No_Kafka_consumer_runs_in_Testing()
    {
        Assert.DoesNotContain(
            factory.Services.GetServices<IHostedService>(),
            service => service.GetType().Name == "KafkaConsumerService");
    }

    [Fact]
    public async Task A_consumed_event_is_recorded_once_in_the_inbox()
    {
        var consumed = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 10_000, "BDT", "beneficiary-1");
        var message = Message("wallet.payout-requested.v1", consumed);
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "payout", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "payout", CancellationToken.None); // a redelivery: skipped by the inbox

        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<InboxMessage>();
        var recorded = Assert.Single(await inbox.Where(m => m.EventId == consumed.EventId).ToListAsync());
        Assert.Equal("payout", recorded.Consumer);
        Assert.Equal("wallet.payout-requested.v1", recorded.EventName);
    }

    [Fact]
    public async Task Events_Payout_does_not_consume_are_skipped()
    {
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();
        var message = Message("wallet.withdrawal-requested.v1", new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 10_000, "BDT", "beneficiary-1"));

        Assert.Equal(DispatchOutcome.UnknownEvent, await dispatcher.DispatchAsync(message, "payout", CancellationToken.None));
    }

    private IncomingMessage Message(string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        return new IncomingMessage(
            "payout.requests",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
    }
}
