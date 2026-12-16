using System.Reflection;
using System.Text.RegularExpressions;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Notification.Application.IntegrationEvents;
using Notification.Infrastructure.Messaging;

namespace Notification.Infrastructure.UnitTests;

public partial class MessagingTests
{
    [Fact]
    public void The_consumer_defaults_follow_the_event_contract()
    {
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal("notification", options.GroupId);
        Assert.Equal(["wallet.events", "kyc.customers"], options.Topics);
        Assert.Equal("notification.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Configuration_overrides_the_consumer_defaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Consumer:GroupId"] = "notification-blue",
            ["Messaging:Consumer:Topics:0"] = "wallet.events",
            ["Messaging:Consumer:MaxAttempts"] = "2",
        }).Build();
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(configuration, options);

        Assert.Equal("notification-blue", options.GroupId);
        Assert.Equal(["wallet.events"], options.Topics);
        Assert.Equal(2, options.MaxAttempts);
        Assert.Equal("notification.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Every_event_has_a_versioned_wire_name_and_Notification_only_consumes()
    {
        var events = typeof(NotificationTopics).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();
        Assert.NotEmpty(events);

        foreach (var type in events)
        {
            var name = type.GetCustomAttribute<EventNameAttribute>()?.Name;
            Assert.NotNull(name);
            Assert.Matches(WireName(), name);
            Assert.EndsWith(".Consumed", type.Namespace, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex(@"^(kyc|screening|wallet|payout)\.[a-z]+(-[a-z]+)*\.v[0-9]+$")]
    private static partial Regex WireName();
}
