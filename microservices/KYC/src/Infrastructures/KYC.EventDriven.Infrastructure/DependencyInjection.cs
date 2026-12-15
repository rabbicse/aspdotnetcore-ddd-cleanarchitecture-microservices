using Confluent.Kafka;
using KYC.Application.Abstractions;
using KYC.EventDriven.Infrastructure.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using System.Diagnostics.Metrics;

namespace KYC.EventDriven.Infrastructure;

/// <summary>Dependency injection for event-driven integration: integration events leave KYC through a transactional outbox.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the event registry, the Kafka producer and publisher, and the background relay that moves
    /// outbox messages to Kafka. The outbox's storage is provided by the write-side infrastructure
    /// (<see cref="IOutboxStore"/> and <see cref="IIntegrationEventOutbox"/>).
    /// </summary>
    public static IServiceCollection AddEventDrivenInfrastructureServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // Every integration event KYC defines, under its stable wire name.
        services.AddSingleton(new IntegrationEventRegistry().RegisterFromAssembly(typeof(IntegrationEvent).Assembly));

        services.AddOptions<KafkaOptions>()
            .BindConfiguration(KafkaOptions.SectionName)
            // The broker address is a connection string like the others (ConnectionStrings:Kafka) unless set explicitly.
            .PostConfigure<IConfiguration>((options, config) =>
            {
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = config.GetConnectionString("Kafka") ?? string.Empty;
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<OutboxOptions>()
            .BindConfiguration(OutboxOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton<IProducer<string, string>>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<KafkaOptions>>().Value;
            return new ProducerBuilder<string, string>(new ProducerConfig
            {
                BootstrapServers = settings.BootstrapServers,
                ClientId = settings.ClientId,
                Acks = Acks.All,
                EnableIdempotence = true,
                MessageTimeoutMs = 10_000,
                AllowAutoCreateTopics = true,
            }).Build();
        });
        services.TryAddSingleton<IMessagePublisher, KafkaMessagePublisher>();

        // The relay's spans and metrics ("KYC" source and meter); collected only when observability is enabled.
        services.TryAddSingleton(provider => new OutboxTelemetry(provider.GetService<IMeterFactory>()));

        // The relay does nothing when Messaging:Outbox:Enabled is false (the in-process API tests have no broker).
        services.AddHostedService<OutboxRelay>();

        return services;
    }
}
