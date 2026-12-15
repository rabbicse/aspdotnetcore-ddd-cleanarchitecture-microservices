using System.Diagnostics;

namespace KYC.EventDriven.Infrastructure;

/// <summary>Formats an activity's W3C trace context (https://www.w3.org/TR/trace-context/).</summary>
public static class W3CTraceContext
{
    /// <summary>The <c>traceparent</c> of <paramref name="activity"/> (version 00), or null if it has none.</summary>
    public static string? TraceParentOf(Activity? activity) =>
        activity is { IdFormat: ActivityIdFormat.W3C }
            ? $"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{(activity.Recorded ? "01" : "00")}"
            : null;

    /// <summary>The <c>tracestate</c> of <paramref name="activity"/>, or null if it has none or it is too long to keep.</summary>
    public static string? TraceStateOf(Activity? activity) =>
        activity is { IdFormat: ActivityIdFormat.W3C, TraceStateString: { Length: > 0 and <= OutboxMessage.MaxTraceStateLength } traceState }
            ? traceState
            : null;
}
