using System.Reflection;
using System.Text.RegularExpressions;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Screening.Application.IntegrationEvents;
using Screening.Infrastructure.Messaging;

namespace Screening.Infrastructure.UnitTests;

public partial class MessagingTests
{
    [Fact]
    public void The_consumer_defaults_follow_the_event_contract()
    {
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal("screening", options.GroupId);
        Assert.Equal(["kyc.customers", "screening.requests"], options.Topics);
        Assert.Equal("screening.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Configuration_overrides_the_consumer_defaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Consumer:GroupId"] = "screening-blue",
            ["Messaging:Consumer:Topics:0"] = ScreeningTopics.KycCustomers,
            ["Messaging:Consumer:MaxAttempts"] = "2",
        }).Build();
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(configuration, options);

        Assert.Equal("screening-blue", options.GroupId);
        Assert.Equal([ScreeningTopics.KycCustomers], options.Topics);
        Assert.Equal(2, options.MaxAttempts);
        Assert.Equal("screening.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Every_event_has_a_versioned_wire_name_and_Screening_publishes_only_screening_events()
    {
        var events = typeof(ScreeningTopics).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();
        Assert.NotEmpty(events);

        foreach (var type in events)
        {
            var name = type.GetCustomAttribute<EventNameAttribute>()?.Name;
            Assert.NotNull(name);
            Assert.Matches(WireName(), name);
            var consumed = type.Namespace!.EndsWith(".Consumed", StringComparison.Ordinal);
            Assert.True(consumed || name.StartsWith("screening.", StringComparison.Ordinal), $"{type.Name} publishes {name}");
        }
    }

    [GeneratedRegex(@"^(kyc|screening|wallet|payout)\.[a-z]+(-[a-z]+)*\.v[0-9]+$")]
    private static partial Regex WireName();
}
