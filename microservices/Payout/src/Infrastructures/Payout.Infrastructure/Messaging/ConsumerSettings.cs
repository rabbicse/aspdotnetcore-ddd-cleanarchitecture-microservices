using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Payout.Application.IntegrationEvents;

namespace Payout.Infrastructure.Messaging;

/// <summary>
/// Payout.Worker's consumer: <c>Messaging:Consumer</c>, with defaults for the group, the topics and the dead-letter
/// topic (one per service, docs/events.md).
/// </summary>
public static class ConsumerSettings
{
    public const string SectionName = "Messaging:Consumer";

    /// <summary><c>Messaging:Consumer:Enabled</c>: false runs no consumer (the Testing environment has no broker).</summary>
    public const string EnabledKey = SectionName + ":Enabled";

    /// <summary>The consumer group. Its offsets, and its inbox rows, are kept under this name.</summary>
    public const string DefaultGroupId = "payout";

    /// <summary>The topics Payout reads (microservices/Payout/README.md): Wallet's payout requests and the bank's
    /// answers; it skips the events on them it has no handler for.</summary>
    public static IReadOnlyList<string> DefaultTopics { get; } =
        [PayoutTopics.PayoutRequests, PayoutTopics.BankPaymentResults];

    public static void Apply(IConfiguration configuration, KafkaConsumerOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        options.DeadLetterTopic = PayoutTopics.DeadLetter;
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
