using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Accounting.Application.IntegrationEvents;

namespace Accounting.Infrastructure.Messaging;

/// <summary>
/// Accounting.Worker's consumer: <c>Messaging:Consumer</c>, with defaults for the group, the topics and the dead-letter
/// topic (one per service, docs/events.md).
/// </summary>
public static class ConsumerSettings
{
    public const string SectionName = "Messaging:Consumer";

    /// <summary><c>Messaging:Consumer:Enabled</c>: false runs no consumer (the Testing environment has no broker).</summary>
    public const string EnabledKey = SectionName + ":Enabled";

    /// <summary>The consumer group. Its offsets, and its inbox rows, are kept under this name.</summary>
    public const string DefaultGroupId = "accounting";

    /// <summary>The topics Accounting reads (the README's posting rules); it skips the events on them it has no handler for.</summary>
    public static IReadOnlyList<string> DefaultTopics { get; } =
        [AccountingTopics.WalletEvents, AccountingTopics.ScreeningRequests, AccountingTopics.PayoutRequests, AccountingTopics.PayoutResults];

    public static void Apply(IConfiguration configuration, KafkaConsumerOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        options.DeadLetterTopic = AccountingTopics.DeadLetter;
        configuration.GetSection(SectionName).Bind(options);

        if (string.IsNullOrWhiteSpace(options.GroupId))
        {
            options.GroupId = DefaultGroupId;
        }

        if (options.Topics.Count == 0)
        {
            options.Topics.AddRange(DefaultTopics);
        }
    }
}
