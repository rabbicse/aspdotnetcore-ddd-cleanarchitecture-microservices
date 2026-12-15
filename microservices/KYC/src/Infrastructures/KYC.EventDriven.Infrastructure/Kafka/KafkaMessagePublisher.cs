using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace KYC.EventDriven.Infrastructure.Kafka;

/// <summary>
/// Publishes outbox messages to KYC's Kafka topic, keyed by partition key, and waits for the broker's acknowledgement.
/// The event name and id travel in headers; the message value is the event JSON.
/// </summary>
public sealed class KafkaMessagePublisher(IProducer<string, string> producer, IOptions<KafkaOptions> options) : IMessagePublisher
{
    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var kafkaMessage = new Message<string, string>
        {
            Key = message.PartitionKey.ToString("D"),
            Value = message.Payload,
            Headers =
            [
                new Header(KafkaHeaders.EventName, Encoding.UTF8.GetBytes(message.Name)),
                new Header(KafkaHeaders.EventId, Encoding.UTF8.GetBytes(message.Id.ToString("D"))),
                new Header(KafkaHeaders.OccurredOn,
                    Encoding.UTF8.GetBytes(message.OccurredOnUtc.ToString("O", CultureInfo.InvariantCulture))),
            ],
        };

        // Throws ProduceException if the broker did not persist the message, which the relay treats as a failure.
        await producer.ProduceAsync(options.Value.PublishTopic, kafkaMessage, cancellationToken);
    }
}
