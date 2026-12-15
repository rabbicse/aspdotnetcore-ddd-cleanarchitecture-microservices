using KYC.Application.UseCases.Customers.IntegrationEvents;
using Mehedi.EventBus.Kafka;

namespace KYC.Worker;

/// <summary>The projection consumer's settings: <c>Messaging:Consumer</c>, with defaults for the group and topic.</summary>
public static class ConsumerSettings
{
    public const string SectionName = "Messaging:Consumer";

    /// <summary>The consumer group. Its offsets, and its inbox rows, are kept under this name.</summary>
    public const string DefaultGroupId = "kyc-projections";

    public static void Apply(IConfiguration configuration, KafkaConsumerOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        configuration.GetSection(SectionName).Bind(options);
        if (string.IsNullOrWhiteSpace(options.GroupId))
        {
            options.GroupId = DefaultGroupId;
        }

        if (options.Topics.Count == 0)
        {
            options.Topics.Add(KycTopics.Customers);
        }
    }
}
