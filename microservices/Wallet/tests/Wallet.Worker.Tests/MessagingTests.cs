using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Worker.Tests;

public class MessagingTests(WalletWorkerFactory factory) : IClassFixture<WalletWorkerFactory>
{
    [Fact]
    public void The_consumed_events_have_handlers()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CustomerVerifiedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<TransferClearedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<TransferFlaggedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<PayoutSucceededIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<PayoutFailedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CardChargeApprovedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CardChargeDeclinedIntegrationEvent>>());
    }

    [Fact]
    public void The_shard_routing_runs_first_then_the_inbox()
    {
        using var scope = factory.Services.CreateScope();

        var filters = scope.ServiceProvider.GetServices<IConsumeFilter>().Select(filter => filter.GetType().Name).ToList();
        Assert.Equal(2, filters.Count);
        Assert.Equal("ShardRoutingFilter", filters[0]);
        Assert.StartsWith("InboxFilter", filters[1], StringComparison.Ordinal);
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
        var verified = new CustomerVerifiedIntegrationEvent(Guid.NewGuid());
        var message = Message("kyc.customer-verified.v1", verified);
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None); // a redelivery: skipped by the inbox

        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<InboxMessage>();
        var recorded = Assert.Single(await inbox.Where(m => m.EventId == verified.EventId).ToListAsync());
        Assert.Equal("wallet", recorded.Consumer);
        Assert.Equal("kyc.customer-verified.v1", recorded.EventName);
    }

    [Fact]
    public async Task Events_Wallet_does_not_consume_are_skipped()
    {
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();
        var message = Message("kyc.customer-created.v1", new CustomerVerifiedIntegrationEvent(Guid.NewGuid()));

        Assert.Equal(DispatchOutcome.UnknownEvent, await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None));
    }

    private IncomingMessage Message(string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        return new IncomingMessage(
            "kyc.customers",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
    }
}
