using System.Globalization;
using System.Text.Json;

namespace Screening.Search.Elasticsearch.Infrastructure.Cdc;

/// <summary>What happened to a row.</summary>
public enum CdcOperation
{
    /// <summary>Created, updated, or read by the snapshot: the row as it now is.</summary>
    Upsert,

    /// <summary>Deleted (Debezium's rewritten delete, which still carries the change's LSN).</summary>
    Delete,

    /// <summary>The tombstone after a delete (null value, for log compaction). No version.</summary>
    Tombstone,
}

/// <summary>
/// One change of a row, as Debezium's PostgreSQL connector publishes it with the <c>ExtractNewRecordState</c> transform
/// (JSON, no schemas): the key is the primary key (<c>{"id": "..."}</c>), the value the row's columns plus
/// <c>__op</c>, <c>__lsn</c>, <c>__source_ts_ms</c> and <c>__deleted</c>.
/// </summary>
/// <param name="Id">The row's primary key.</param>
/// <param name="Operation">What happened.</param>
/// <param name="Version">
/// The change's LSN (position in PostgreSQL's write-ahead log): larger for every later change of the row, the same
/// for a redelivery. Snapshot reads carry the snapshot's LSN, which is older than any change streamed after it. Null
/// for tombstones.
/// </param>
/// <param name="Row">The row's columns (upserts only).</param>
/// <param name="SourceTimestamp">When the change committed in PostgreSQL (for the lag metric), if known.</param>
public sealed record CdcChange(string Id, CdcOperation Operation, long? Version, JsonElement? Row, DateTimeOffset? SourceTimestamp)
{
    /// <summary>Reads Debezium's key and value.</summary>
    /// <exception cref="CdcFormatException">The message is not a change Screening understands (it is skipped).</exception>
    public static CdcChange Parse(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value, bool valueIsNull)
    {
        string id;
        try
        {
            using var keyDocument = JsonDocument.Parse(key.ToArray());
            id = keyDocument.RootElement.ValueKind == JsonValueKind.Object
                 && keyDocument.RootElement.TryGetProperty("id", out var idProperty)
                 && idProperty.ValueKind == JsonValueKind.String
                ? idProperty.GetString()!
                : throw new CdcFormatException("The key has no string \"id\".");
        }
        catch (JsonException exception)
        {
            throw new CdcFormatException("The key is not JSON.", exception);
        }

        if (valueIsNull || value.IsEmpty)
        {
            return new CdcChange(id, CdcOperation.Tombstone, null, null, null);
        }

        JsonElement row;
        try
        {
            using var valueDocument = JsonDocument.Parse(value.ToArray());
            row = valueDocument.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new CdcFormatException("The value is not JSON.", exception);
        }

        if (row.ValueKind != JsonValueKind.Object)
        {
            throw new CdcFormatException("The value is not a JSON object.");
        }

        var lsn = row.TryGetProperty("__lsn", out var lsnProperty) && lsnProperty.ValueKind == JsonValueKind.Number
            ? lsnProperty.GetInt64()
            : throw new CdcFormatException("The value has no \"__lsn\" (configure ExtractNewRecordState with add.fields=op,lsn,source.ts_ms).");

        DateTimeOffset? committed = row.TryGetProperty("__source_ts_ms", out var tsProperty) && tsProperty.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeMilliseconds(tsProperty.GetInt64())
            : null;

        var deleted = (row.TryGetProperty("__deleted", out var deletedProperty) && deletedProperty.ValueKind == JsonValueKind.String
                       && deletedProperty.GetString() == "true")
                      || (row.TryGetProperty("__op", out var opProperty) && opProperty.ValueKind == JsonValueKind.String && opProperty.GetString() == "d");

        return deleted
            ? new CdcChange(id, CdcOperation.Delete, lsn, null, committed)
            : new CdcChange(id, CdcOperation.Upsert, lsn, row, committed);
    }
}

/// <summary>A CDC message Screening cannot read. It is logged and skipped (retrying would never fix it).</summary>
public sealed class CdcFormatException : Exception
{
    public CdcFormatException() { }

    public CdcFormatException(string message) : base(message) { }

    public CdcFormatException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Reads Debezium's JSON for PostgreSQL types (uuid and text as strings, timestamptz as ISO-8601 strings).</summary>
internal static class CdcColumns
{
    public static string? String(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static string RequiredString(JsonElement row, string column) =>
        String(row, column) ?? throw new CdcFormatException($"Column \"{column}\" is missing or not a string.");

    public static long? Long(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;

    public static double? Double(JsonElement row, string column) => row.TryGetProperty(column, out var value) ? value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        // decimal.handling.mode=string, or a double Debezium wrote as "NaN".
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    } : null;

    public static bool Bool(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>A <c>timestamp with time zone</c> (Debezium's ZonedTimestamp: an ISO-8601 string), as UTC.</summary>
    public static DateTime? Time(JsonElement row, string column)
    {
        var text = String(row, column);
        if (text is null)
        {
            // timestamp without time zone, if a column ever is one: microseconds since the epoch.
            return Long(row, column) is { } micros ? DateTime.UnixEpoch.AddTicks(micros * 10) : null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.UtcDateTime
            : throw new CdcFormatException($"Column \"{column}\" is not a timestamp.");
    }

    public static IReadOnlyList<string> Strings(JsonElement row, string column)
    {
        if (!row.TryGetProperty(column, out var value))
        {
            return [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.Array => [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
            // SQLite or a JSON column: the array serialised as text.
            JsonValueKind.String when value.GetString() is { Length: > 0 } json && json.StartsWith('[') =>
                JsonSerializer.Deserialize<string[]>(json) ?? [],
            _ => [],
        };
    }
}
