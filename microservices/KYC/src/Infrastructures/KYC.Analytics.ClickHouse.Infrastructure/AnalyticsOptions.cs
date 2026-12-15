using System.ComponentModel.DataAnnotations;

namespace KYC.Analytics.ClickHouse.Infrastructure;

/// <summary>Settings of the analytics feed (configuration section <c>Analytics</c>).</summary>
public sealed class AnalyticsOptions
{
    public const string SectionName = "Analytics";

    /// <summary>
    /// Turns analytics on. Off by default: the service runs without ClickHouse, and the analytics endpoints answer 503.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>Rows written to ClickHouse in one insert at most.</summary>
    [Range(1, 100_000)]
    public int BatchSize { get; set; } = 500;

    /// <summary>The longest a row waits in the buffer before it is written, even if the batch is not full.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Rows the in-memory buffer holds. When it is full, new rows are dropped (and logged), never awaited.</summary>
    [Range(1, 1_000_000)]
    public int BufferCapacity { get; set; } = 10_000;

    /// <summary>Attempts to insert one batch before it is dropped. Retrying is safe: the table de-duplicates by event id.</summary>
    [Range(1, 10)]
    public int MaxInsertAttempts { get; set; } = 3;
}
