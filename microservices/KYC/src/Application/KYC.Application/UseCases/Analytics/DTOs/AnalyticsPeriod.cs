namespace KYC.Application.UseCases.Analytics.DTOs;

/// <summary>A half-open UTC time window <c>[From, To)</c> an analytics query covers.</summary>
public sealed record AnalyticsPeriod(DateTime From, DateTime To)
{
    /// <summary>The window used when the caller gives no <c>from</c>.</summary>
    public static readonly TimeSpan DefaultLength = TimeSpan.FromDays(30);

    /// <summary>The longest window a query may cover.</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromDays(366);

    /// <summary>
    /// Resolves the optional query-string bounds: <c>to</c> defaults to now, <c>from</c> to 30 days before <c>to</c>.
    /// Both are converted to UTC (a value without a time zone is taken to be UTC already).
    /// </summary>
    public static AnalyticsPeriod Resolve(DateTime? from, DateTime? to, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var end = to is { } toValue ? ToUtc(toValue) : clock.GetUtcNow().UtcDateTime;
        var start = from is { } fromValue
            ? ToUtc(fromValue)
            : end.Ticks > DefaultLength.Ticks ? end - DefaultLength : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        return new AnalyticsPeriod(start, end);
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
