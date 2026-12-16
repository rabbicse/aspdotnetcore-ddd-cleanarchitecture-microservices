using KYC.Application;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Screening;
using KYC.EventDriven.Infrastructure;
using KYC.Worker;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KYC.Infrastructure.UnitTests.EventDriven;

/// <summary>KYC.Worker runs two consumer groups in one process: projections and screening results.</summary>
public class WorkerConsumerTests
{
    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new[] { ("ConnectionStrings:Kafka", "kafka:9092") }.Concat(settings)
                .ToDictionary(s => s.Item1, s => (string?)s.Item2))
            .Build();

    private static ServiceProvider Build(IConfiguration configuration)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddApplications();
        services.AddEventDrivenInfrastructureServices(configuration).AddKycConsumers(configuration);
        return services.BuildServiceProvider();
    }

    private static KafkaConsumerOptions Apply(Action<IConfiguration, KafkaConsumerOptions> apply, IConfiguration configuration)
    {
        var options = new KafkaConsumerOptions();
        apply(configuration, options);
        return options;
    }

    [Fact]
    public void Both_consumer_groups_run_as_hosted_services()
    {
        using var provider = Build(Configuration());

        var groups = provider.GetServices<IHostedService>().OfType<KafkaConsumerService>().Select(c => c.GroupId).Order().ToList();

        Assert.Equal(["kyc-projections", "kyc-screening"], groups);
    }

    [Fact]
    public void The_screening_consumer_can_be_switched_off()
    {
        using var provider = Build(Configuration(("Messaging:ScreeningConsumer:Enabled", "false")));

        var groups = provider.GetServices<IHostedService>().OfType<KafkaConsumerService>().Select(c => c.GroupId).ToList();

        Assert.Equal(["kyc-projections"], groups);
    }

    [Fact]
    public void Screening_results_are_handled_under_their_contract_names()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddEventDrivenInfrastructureServices(Configuration()).AddKycConsumers(Configuration());
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<EventTypeRegistry>();

        Assert.Equal("screening.customer-cleared.v1", registry.GetName(typeof(CustomerClearedIntegrationEvent)));
        Assert.Equal("screening.customer-flagged.v1", registry.GetName(typeof(CustomerFlaggedIntegrationEvent)));
        Assert.Single(services, d => d.ServiceType == typeof(IIntegrationEventHandler<CustomerClearedIntegrationEvent>)
                                     && d.ImplementationType == typeof(ScreeningResultHandler));
        Assert.Single(services, d => d.ServiceType == typeof(IIntegrationEventHandler<CustomerFlaggedIntegrationEvent>)
                                     && d.ImplementationType == typeof(ScreeningResultHandler));
        Assert.Single(services, d => d.ServiceType == typeof(IIntegrationEventHandler<CustomerCreatedIntegrationEvent>));
    }

    [Fact]
    public void The_screening_consumer_defaults_to_its_own_group_topic_and_dead_letter_topic()
    {
        var options = Apply(ScreeningConsumerSettings.Apply, Configuration(
            ("Messaging:Consumer:GroupId", "kyc-projections"),
            ("Messaging:Consumer:Topics:0", "kyc.customers"),
            ("Messaging:Consumer:MaxAttempts", "7"),
            ("Messaging:Consumer:CreateMissingTopics", "true")));

        Assert.Equal("kyc-screening", options.GroupId);
        Assert.Equal(["screening.results"], options.Topics);
        Assert.Equal("kyc.dlq", options.DeadLetterTopic);
        // Retry and topic settings are shared with the projection consumer.
        Assert.Equal(7, options.MaxAttempts);
        Assert.True(options.CreateMissingTopics);
    }

    [Fact]
    public void The_screening_consumer_settings_can_be_overridden()
    {
        var options = Apply(ScreeningConsumerSettings.Apply, Configuration(
            ("Messaging:ScreeningConsumer:GroupId", "kyc-screening-blue"),
            ("Messaging:ScreeningConsumer:MaxAttempts", "3"),
            ("Messaging:ScreeningConsumer:DeadLetterTopic", "{topic}.dlq")));

        Assert.Equal("kyc-screening-blue", options.GroupId);
        Assert.Equal(3, options.MaxAttempts);
        Assert.Equal("{topic}.dlq", options.DeadLetterTopic);
        Assert.Equal([ScreeningTopics.Results], options.Topics);
    }

    [Fact]
    public void The_projection_consumer_keeps_its_defaults()
    {
        var options = Apply(ConsumerSettings.Apply, Configuration());

        Assert.Equal("kyc-projections", options.GroupId);
        Assert.Equal([KycTopics.Customers], options.Topics);
        Assert.Equal("{topic}.dlq", options.DeadLetterTopic);
    }
}
