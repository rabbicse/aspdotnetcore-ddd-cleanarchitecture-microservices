using System.ComponentModel.DataAnnotations;

namespace KYC.EventDriven.Infrastructure.Kafka;

/// <summary>Kafka settings (configuration section <c>Messaging:Kafka</c>).</summary>
public sealed class KafkaOptions
{
    public const string SectionName = "Messaging:Kafka";

    /// <summary>Comma-separated <c>host:port</c> list of brokers.</summary>
    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>Identifies this service in broker logs and metrics.</summary>
    [Required]
    public string ClientId { get; set; } = "kyc-api";

    /// <summary>The topic KYC publishes its integration events to.</summary>
    [Required]
    public string PublishTopic { get; set; } = "kyc.customers";
}
