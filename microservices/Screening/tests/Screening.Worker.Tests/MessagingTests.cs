using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Screening.Application.IntegrationEvents.Consumed;
using Screening.Infrastructure.Persistence;

namespace Screening.Worker.Tests;

public class MessagingTests(ScreeningWorkerFactory factory) : IClassFixture<ScreeningWorkerFactory>
{
    [Fact]
    public void The_consumed_events_have_handlers()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CustomerCreatedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<CustomerUpdatedIntegrationEvent>>());
        Assert.NotEmpty(scope.ServiceProvider.GetServices<IIntegrationEventHandler<TransferScreeningRequestedIntegrationEvent>>());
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
        var consumed = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");
        var message = Message("kyc.customer-created.v1", consumed);
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "screening", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "screening", CancellationToken.None); // a redelivery: skipped by the inbox

        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<InboxMessage>();
        var recorded = Assert.Single(await inbox.Where(m => m.EventId == consumed.EventId).ToListAsync());
        Assert.Equal("screening", recorded.Consumer);
        Assert.Equal("kyc.customer-created.v1", recorded.EventName);
    }

    [Fact]
    public async Task Events_Screening_does_not_consume_are_skipped()
    {
        var dispatcher = factory.Services.GetRequiredService<IMessageDispatcher>();
        var message = Message("kyc.customer-verified.v1", new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending"));

        Assert.Equal(DispatchOutcome.UnknownEvent, await dispatcher.DispatchAsync(message, "screening", CancellationToken.None));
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
