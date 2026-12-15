using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.EventDriven.Infrastructure;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.EventDriven;

public class EventBusRegistrationTests
{
    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddEventDrivenInfrastructureServices(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Every_customer_event_is_registered_under_its_wire_name()
    {
        using var provider = Build(("ConnectionStrings:Kafka", "kafka:9092"));
        var registry = provider.GetRequiredService<EventTypeRegistry>();

        Assert.Equal("kyc.customer-created.v1", registry.GetName(typeof(CustomerCreatedIntegrationEvent)));
        Assert.Equal("kyc.customer-updated.v1", registry.GetName(typeof(CustomerUpdatedIntegrationEvent)));
        Assert.Equal("kyc.customer-verified.v1", registry.GetName(typeof(CustomerVerifiedIntegrationEvent)));
        Assert.Equal("kyc.customer-rejected.v1", registry.GetName(typeof(CustomerRejectedIntegrationEvent)));
        Assert.Equal("kyc.customer-deleted.v1", registry.GetName(typeof(CustomerDeletedIntegrationEvent)));
    }

    [Fact]
    public void The_broker_address_falls_back_to_the_kafka_connection_string()
    {
        using var provider = Build(("ConnectionStrings:Kafka", "kafka:9092"), ("Messaging:Kafka:ClientId", "kyc-api"));

        var options = provider.GetRequiredService<IOptions<KafkaOptions>>().Value;

        Assert.Equal("kafka:9092", options.BootstrapServers);
        Assert.Equal("kyc-api", options.ClientId);
    }

    [Fact]
    public void An_explicit_broker_address_wins()
    {
        using var provider = Build(("ConnectionStrings:Kafka", "kafka:9092"), ("Messaging:Kafka:BootstrapServers", "broker-1:9092"));

        Assert.Equal("broker-1:9092", provider.GetRequiredService<IOptions<KafkaOptions>>().Value.BootstrapServers);
    }

    [Fact]
    public void The_outbox_relay_settings_come_from_messaging_outbox()
    {
        using var provider = Build(
            ("ConnectionStrings:Kafka", "kafka:9092"), ("Messaging:Outbox:RelayEnabled", "false"), ("Messaging:Outbox:BatchSize", "20"));

        var options = provider.GetRequiredService<IOptions<OutboxOptions>>().Value;

        Assert.False(options.RelayEnabled);
        Assert.Equal(20, options.BatchSize);
    }
}
