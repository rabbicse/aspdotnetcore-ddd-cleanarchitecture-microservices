using KYC.Application.UseCases.Screening;
using Mehedi.EventBus.Kafka;

namespace KYC.Worker;

/// <summary>
/// The screening-results consumer's settings: the retry and topic-creation settings of <c>Messaging:Consumer</c>, then
/// <c>Messaging:ScreeningConsumer</c> on top, with its own group, topic and dead-letter topic.
/// </summary>
/// <remarks>
/// A second consumer group in the same process (Mehedi.EventBus.Kafka runs one hosted consumer per
/// <c>AddKafkaConsumer</c> call). Its own group keeps its offsets and its inbox rows apart from the projections'.
/// </remarks>
public static class ScreeningConsumerSettings
{
    public const string SectionName = "Messaging:ScreeningConsumer";

    /// <summary>The consumer group. Its offsets, and its inbox rows, are kept under this name.</summary>
    public const string DefaultGroupId = "kyc-screening";

    /// <summary>KYC's dead-letter topic for what it consumes from other services (docs/events.md, "Dead letters").</summary>
    public const string DefaultDeadLetterTopic = "kyc.dlq";

    /// <summary>Whether the worker consumes screening results (<c>Messaging:ScreeningConsumer:Enabled</c>, default true).</summary>
    public static bool IsEnabled(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue($"{SectionName}:Enabled", defaultValue: true);
    }

    public static void Apply(IConfiguration configuration, KafkaConsumerOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        // Shared defaults (attempts, backoff, CreateMissingTopics) from the projection consumer's section...
        configuration.GetSection(ConsumerSettings.SectionName).Bind(options);

        // ...but never its identity: group, topics and dead-letter topic are this consumer's own.
        options.GroupId = DefaultGroupId;
        options.Topics.Clear();
        options.DeadLetterTopic = DefaultDeadLetterTopic;

        configuration.GetSection(SectionName).Bind(options);
        if (string.IsNullOrWhiteSpace(options.GroupId))
        {
            options.GroupId = DefaultGroupId;
        }

        if (options.Topics.Count == 0)
        {
            options.Topics.Add(ScreeningTopics.Results);
        }
    }
}
