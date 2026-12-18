using System.Diagnostics;
using System.Text.Json;
using KYC.Application.Abstractions.Idempotency;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// The metadata stored with an event: the W3C trace context of the change, and the idempotency records the change
/// stored (ADR 0006: they commit with the change, the <c>idempotency_keys</c> table is an index of them).
/// </summary>
public sealed record EventMetadata
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string? TraceParent { get; init; }

    public string? TraceState { get; init; }

    /// <summary>The idempotency records of the change (only on its first event).</summary>
    public IReadOnlyList<IdempotencyRecord> Idempotency { get; init; } = [];

    /// <summary>The current trace context and <paramref name="records"/>.</summary>
    public static EventMetadata Capture(IReadOnlyList<IdempotencyRecord> records) => new()
    {
        TraceParent = Activity.Current?.Id is { } id && Activity.Current.IdFormat == ActivityIdFormat.W3C ? id : null,
        TraceState = Activity.Current?.TraceStateString,
        Idempotency = records,
    };

    public byte[] ToUtf8() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>Reads stored metadata; empty or unreadable metadata (events of the old side log) is an empty record.</summary>
    public static EventMetadata From(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return new EventMetadata();
        }

        try
        {
            return JsonSerializer.Deserialize<EventMetadata>(utf8.Span, Json) ?? new EventMetadata();
        }
        catch (JsonException)
        {
            return new EventMetadata();
        }
    }
}
