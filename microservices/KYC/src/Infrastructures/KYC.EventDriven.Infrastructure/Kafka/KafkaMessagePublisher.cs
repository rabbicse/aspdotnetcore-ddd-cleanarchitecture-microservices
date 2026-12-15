using System.Diagnostics;
using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace KYC.EventDriven.Infrastructure.Kafka;

/// <summary>
/// Publishes outbox messages to KYC's Kafka topic, keyed by partition key, and waits for the broker's acknowledgement.
/// The event name and id travel in headers; the message value is the event JSON. The W3C trace context travels in the
/// <c>traceparent</c>/<c>tracestate</c> headers: that of the current span (the relay's publish span) or, without one,
/// the context stored with the message when the event was staged.
/// </summary>
public sealed class KafkaMessagePublisher(IProducer<string, string> producer, IOptions<KafkaOptions> options) : IMessagePublisher
{
    public string? MessagingSystem => "kafka";

    public string? DestinationName => options.Value.PublishTopic;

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
        AddTraceContext(kafkaMessage.Headers, message);

        // Throws ProduceException if the broker did not persist the message, which the relay treats as a failure.
        await producer.ProduceAsync(options.Value.PublishTopic, kafkaMessage, cancellationToken);
    }

    private static void AddTraceContext(Headers headers, OutboxMessage message)
    {
        var current = Activity.Current;
        var traceParent = W3CTraceContext.TraceParentOf(current);
        var traceState = traceParent is null ? message.TraceState : W3CTraceContext.TraceStateOf(current);
        traceParent ??= message.TraceParent;

        if (string.IsNullOrEmpty(traceParent))
        {
            return;
        }

        headers.Add(KafkaHeaders.TraceParent, Encoding.UTF8.GetBytes(traceParent));
        if (!string.IsNullOrEmpty(traceState))
        {
            headers.Add(KafkaHeaders.TraceState, Encoding.UTF8.GetBytes(traceState));
        }
    }
}
