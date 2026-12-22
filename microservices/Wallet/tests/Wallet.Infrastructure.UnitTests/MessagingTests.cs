using System.Reflection;
using System.Text.RegularExpressions;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Wallet.Application.IntegrationEvents;
using Wallet.Infrastructure.Messaging;

namespace Wallet.Infrastructure.UnitTests;

public partial class MessagingTests
{
    [Fact]
    public void The_consumer_defaults_follow_the_event_contract()
    {
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal("wallet", options.GroupId);
        Assert.Equal(["kyc.customers", "screening.results", "payout.results", "partners.card-charge-results", "wallet.transfer-legs"], options.Topics);
        Assert.Equal("wallet.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Configuration_overrides_the_consumer_defaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Consumer:GroupId"] = "wallet-blue",
            ["Messaging:Consumer:Topics:0"] = "kyc.customers",
            ["Messaging:Consumer:MaxAttempts"] = "2",
        }).Build();
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(configuration, options);

        Assert.Equal("wallet-blue", options.GroupId);
        Assert.Equal(["kyc.customers"], options.Topics);
        Assert.Equal(2, options.MaxAttempts);
        Assert.Equal("wallet.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Every_event_has_a_versioned_wire_name_and_Wallet_publishes_only_wallet_events()
    {
        var events = typeof(WalletTopics).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();
        Assert.NotEmpty(events);

        foreach (var type in events)
        {
            var name = type.GetCustomAttribute<EventNameAttribute>()?.Name;
            Assert.NotNull(name);
            Assert.Matches(WireName(), name);
            var consumed = type.Namespace!.EndsWith(".Consumed", StringComparison.Ordinal);
            Assert.True(consumed || name.StartsWith("wallet.", StringComparison.Ordinal), $"{type.Name} publishes {name}");
        }
    }

    [GeneratedRegex(@"^(kyc|screening|wallet|payout|partners)\.[a-z]+(-[a-z]+)*\.v[0-9]+$")]
    private static partial Regex WireName();
}
