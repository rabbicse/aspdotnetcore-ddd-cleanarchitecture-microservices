namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// The event store as the write side uses it: streams of events, appended with an expected revision, and one
/// subscription across all streams. Implemented on EventStoreDB / KurrentDB (KYC.EventStore.EventStoreDB.Infrastructure)
/// and in memory (<see cref="InMemoryEventStreamStore"/>, for tests).
/// </summary>
public interface IEventStreamStore
{
    /// <summary>The events of <paramref name="stream"/>, oldest first; empty when the stream does not exist.</summary>
    Task<IReadOnlyList<StoredEvent>> ReadStreamAsync(string stream, CancellationToken cancellationToken);

    /// <summary>The last event of <paramref name="stream"/>, or null when the stream does not exist.</summary>
    Task<StoredEvent?> ReadLastEventAsync(string stream, CancellationToken cancellationToken);

    /// <summary>
    /// Appends <paramref name="events"/> to <paramref name="stream"/> if its last event has revision
    /// <paramref name="expectedRevision"/> (<see cref="ExpectedRevision.NoStream"/>: the stream must not exist).
    /// </summary>
    /// <returns>The revision of the last appended event.</returns>
    /// <exception cref="WrongExpectedRevisionException">The stream is elsewhere; nothing was appended.</exception>
    Task<long> AppendAsync(
        string stream, long expectedRevision, IReadOnlyList<EventToAppend> events, CancellationToken cancellationToken);

    /// <summary>The position of the last event in the store (all streams), or null when the store is empty.</summary>
    Task<GlobalPosition?> ReadEndPositionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Every event of the streams whose name starts with <paramref name="streamPrefix"/>, in the store's global order,
    /// after <paramref name="after"/> (from the beginning when null): first the stored ones, then live ones as they are
    /// appended. Ends only when cancelled or when the connection fails.
    /// </summary>
    IAsyncEnumerable<StoredEvent> SubscribeAsync(
        GlobalPosition? after, string streamPrefix, CancellationToken cancellationToken);
}

/// <summary>Expected revisions with a meaning of their own.</summary>
public static class ExpectedRevision
{
    /// <summary>The stream must not exist yet.</summary>
    public const long NoStream = -1;
}

/// <summary>A position in the store's global order (EventStoreDB's <c>$all</c> commit and prepare positions).</summary>
public readonly record struct GlobalPosition(ulong CommitPosition, ulong PreparePosition) : IComparable<GlobalPosition>
{
    public int CompareTo(GlobalPosition other)
    {
        var commit = CommitPosition.CompareTo(other.CommitPosition);
        return commit != 0 ? commit : PreparePosition.CompareTo(other.PreparePosition);
    }

    public static bool operator <(GlobalPosition left, GlobalPosition right) => left.CompareTo(right) < 0;

    public static bool operator >(GlobalPosition left, GlobalPosition right) => left.CompareTo(right) > 0;

    public static bool operator <=(GlobalPosition left, GlobalPosition right) => left.CompareTo(right) <= 0;

    public static bool operator >=(GlobalPosition left, GlobalPosition right) => left.CompareTo(right) >= 0;
}

/// <summary>An event to append.</summary>
/// <param name="EventId">Its id; the store keeps it, and it becomes the integration event's <c>event-id</c>.</param>
/// <param name="EventType">Its type name.</param>
/// <param name="Data">The event as UTF-8 JSON.</param>
/// <param name="Metadata">Metadata as UTF-8 JSON (trace context, idempotency records).</param>
public sealed record EventToAppend(Guid EventId, string EventType, byte[] Data, byte[] Metadata);

/// <summary>An event as stored.</summary>
/// <param name="Stream">The stream it belongs to.</param>
/// <param name="Revision">Its position in the stream (0 for the first).</param>
/// <param name="Position">Its position in the store's global order.</param>
/// <param name="CreatedUtc">When the store appended it.</param>
public sealed record StoredEvent(
    string Stream,
    Guid EventId,
    string EventType,
    ReadOnlyMemory<byte> Data,
    ReadOnlyMemory<byte> Metadata,
    long Revision,
    GlobalPosition Position,
    DateTime CreatedUtc);

/// <summary>An append found the stream at another revision than expected (or existing, or missing); nothing was appended.</summary>
public sealed class WrongExpectedRevisionException : Exception
{
    public WrongExpectedRevisionException(string stream, long expectedRevision, long? actualRevision, Exception? inner = null)
        : base($"Stream {stream} is at revision {actualRevision?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, " +
               $"not {expectedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)}.", inner)
    {
        Stream = stream;
        ExpectedRevision = expectedRevision;
        ActualRevision = actualRevision;
    }

    public string Stream { get; }

    public long ExpectedRevision { get; }

    /// <summary>The revision the stream is at, null when it does not exist (or the store did not say).</summary>
    public long? ActualRevision { get; }
}
