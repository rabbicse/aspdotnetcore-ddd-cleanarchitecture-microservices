using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Notification.Application.IntegrationEvents.Consumed;
using Notification.Infrastructure.Persistence;

namespace Notification.Worker.Tests;

public class MessagingTests(NotificationWorkerFactory factory) : IClassFixture<NotificationWorkerFactory>
{
    [Fact]
    public void The_consumed_events_have_handlers()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CustomerRejectedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<WalletOpenedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<WalletToppedUpIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<TransferCompletedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<TransferRejectedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<WithdrawalCompletedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<WithdrawalFailedIntegrationEvent>>());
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
        var consumed = new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT");
        var message = Message("wallet.opened.v1", consumed);
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "notification", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "notification", CancellationToken.None); // a redelivery: skipped by the inbox

        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Set<InboxMessage>();
        var recorded = Assert.Single(await inbox.Where(m => m.EventId == consumed.EventId).ToListAsync());
        Assert.Equal("notification", recorded.Consumer);
        Assert.Equal("wallet.opened.v1", recorded.EventName);
    }

    [Fact]
    public async Task Events_Notification_does_not_consume_are_skipped()
    {
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();
        var message = Message("kyc.customer-created.v1", new CustomerRejectedIntegrationEvent(Guid.NewGuid()));

        Assert.Equal(DispatchOutcome.UnknownEvent, await dispatcher.DispatchAsync(message, "notification", CancellationToken.None));
    }

    private IncomingMessage Message(string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        return new IncomingMessage(
            "wallet.events",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
    }
}
