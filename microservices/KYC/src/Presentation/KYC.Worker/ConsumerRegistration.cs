using KYC.Application;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;

namespace KYC.Worker;

/// <summary>The worker's consumer groups. Mehedi.EventBus.Kafka runs one hosted consumer per <c>AddKafkaConsumer</c>.</summary>
public static class ConsumerRegistration
{
    /// <summary>
    /// Adds the projection consumer (group <c>kyc-projections</c> on <c>kyc.customers</c>) and, unless
    /// <c>Messaging:ScreeningConsumer:Enabled</c> is false, the screening-results consumer (group <c>kyc-screening</c> on
    /// <c>screening.results</c>, dead letters to <c>kyc.dlq</c>). Handlers are shared by the bus and chosen by event
    /// name, so each group only ever runs the handlers of the events on its own topic.
    /// </summary>
    public static EventBusBuilder AddKycConsumers(this EventBusBuilder bus, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(configuration);

        bus.AddCustomerProjections()
            .AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));

        // The result, the customer's new state and its outbox messages (kyc.customer-verified.v1 / -rejected.v1,
        // published by the API's relay) commit with the inbox mark. Failures are retried, then dead-lettered.
        if (ScreeningConsumerSettings.IsEnabled(configuration))
        {
            bus.AddScreeningResults()
                .AddKafkaConsumer(consumer => ScreeningConsumerSettings.Apply(configuration, consumer));
        }

        return bus;
    }
}
