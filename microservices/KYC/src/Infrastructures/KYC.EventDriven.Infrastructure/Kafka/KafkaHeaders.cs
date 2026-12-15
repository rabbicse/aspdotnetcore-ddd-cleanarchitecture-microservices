namespace KYC.EventDriven.Infrastructure.Kafka;

/// <summary>Names of the Kafka message headers that carry the event envelope. The message value is the event JSON.</summary>
public static class KafkaHeaders
{
    public const string EventName = "event-name";
    public const string EventId = "event-id";
    public const string OccurredOn = "occurred-on";

    /// <summary>W3C trace context (https://www.w3.org/TR/trace-context/), so consumers continue the producer's trace.</summary>
    public const string TraceParent = "traceparent";

    public const string TraceState = "tracestate";
}
