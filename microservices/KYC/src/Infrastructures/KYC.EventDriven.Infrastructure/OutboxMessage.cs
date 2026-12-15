using System.Diagnostics;
using KYC.Application.Abstractions;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// An integration event waiting to be delivered. It is written in the same database transaction as the change
/// that caused it, and a relay delivers it afterwards, so an event is published if, and only if, the change committed.
/// </summary>
public sealed class OutboxMessage
{
    public const int MaxNameLength = 200;

    public const int MaxErrorLength = 2000;

    /// <summary>A W3C <c>traceparent</c> (version 00, the one .NET writes) is exactly 55 characters.</summary>
    public const int MaxTraceParentLength = 55;

    /// <summary>The W3C limit for <c>tracestate</c>. A longer one is not stored.</summary>
    public const int MaxTraceStateLength = 512;

    /// <summary>The id of the integration event.</summary>
    public Guid Id { get; set; }

    /// <summary>The wire name of the event.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The partition key of the event.</summary>
    public Guid PartitionKey { get; set; }

    /// <summary>The event as JSON.</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTime OccurredOnUtc { get; set; }

    /// <summary>Set when the broker accepted the message.</summary>
    public DateTime? PublishedOnUtc { get; set; }

    /// <summary>Set when delivery was given up after too many attempts. Needs an operator.</summary>
    public DateTime? DeadLetteredOnUtc { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    /// <summary>The earliest time the next attempt may start (exponential backoff after a failure).</summary>
    public DateTime NextAttemptOnUtc { get; set; }

    /// <summary>Identifies the relay that holds the message while it publishes it.</summary>
    public Guid? LockId { get; set; }

    public DateTime? LockedUntilUtc { get; set; }

    /// <summary>
    /// The W3C <c>traceparent</c> of the operation that staged the event (usually the HTTP request), so the relay's
    /// publish span, and through the Kafka headers the consumers, continue the same trace. Null when nothing was traced.
    /// </summary>
    public string? TraceParent { get; set; }

    /// <summary>The W3C <c>tracestate</c> that accompanies <see cref="TraceParent"/>, if any.</summary>
    public string? TraceState { get; set; }

    public static OutboxMessage From(IntegrationEvent @event, IntegrationEventRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(registry);

        return new OutboxMessage
        {
            Id = @event.EventId,
            Name = registry.GetName(@event.GetType()),
            PartitionKey = @event.GetPartitionKey(),
            Payload = IntegrationEventSerializer.Serialize(@event),
            OccurredOnUtc = @event.OccurredOnUtc,
            NextAttemptOnUtc = @event.OccurredOnUtc,
        }.WithTraceContext(Activity.Current);
    }

    /// <summary>Records <paramref name="activity"/>'s W3C trace context (nothing if it is null or not W3C).</summary>
    public OutboxMessage WithTraceContext(Activity? activity)
    {
        if (W3CTraceContext.TraceParentOf(activity) is { } traceParent)
        {
            TraceParent = traceParent;
            TraceState = W3CTraceContext.TraceStateOf(activity);
        }

        return this;
    }
}
