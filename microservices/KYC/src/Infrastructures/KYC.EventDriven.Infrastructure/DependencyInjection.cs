using KYC.Application.UseCases.Customers.IntegrationEvents;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// Dependency injection for event-driven integration on Mehedi.EventBus 3.0: integration events leave KYC through the
/// transactional outbox (registered by the write store) and travel over Kafka.
/// </summary>
public static class DependencyInjection
{
    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers the event bus with KYC's integration events and Kafka as the transport, and binds the outbox settings.
    /// The broker address is <c>Messaging:Kafka:BootstrapServers</c>, or the <c>ConnectionStrings:Kafka</c> connection
    /// string when that is not set. Returns the bus so a host can add consumers.
    /// </summary>
    public static EventBusBuilder AddEventDrivenInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxSectionName));

        return services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(KycTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString("Kafka") ?? string.Empty;
                }
            }));
    }
}
