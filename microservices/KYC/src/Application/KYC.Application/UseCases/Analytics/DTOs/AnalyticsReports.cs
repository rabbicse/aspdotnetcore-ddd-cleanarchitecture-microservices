namespace KYC.Application.UseCases.Analytics.DTOs;

/// <summary>
/// The verification funnel of the customers who registered in a period (a cohort). Each customer counts once, by
/// the <i>first</i> decision taken on it: verified, rejected, or still pending.
/// </summary>
/// <param name="VerificationRate">Verified customers as a share of registrations (0 when there are none).</param>
public sealed record FunnelReport(
    DateTime From,
    DateTime To,
    long Registrations,
    long Verified,
    long Rejected,
    long Pending,
    double VerificationRate)
{
    public static FunnelReport Create(AnalyticsPeriod period, long registrations, long verified, long rejected) => new(
        period.From,
        period.To,
        registrations,
        verified,
        rejected,
        Math.Max(0, registrations - verified - rejected),
        Rate(verified, registrations));

    internal static double Rate(long part, long whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 4);
}

/// <summary>
/// How long the first decision (verify or reject) took for the customers who registered in a period and have one.
/// The durations are <c>null</c> when no customer of the cohort has been decided yet.
/// </summary>
public sealed record VerificationTimeReport(
    DateTime From,
    DateTime To,
    long Decided,
    double? AverageSeconds,
    double? MedianSeconds,
    double? P95Seconds);

/// <summary>How many events of one type happened on one (UTC) day.</summary>
public sealed record DailyEventCount(DateOnly Day, string EventType, long Count);

/// <summary>The funnel of one group of a breakdown (one country or one age band).</summary>
/// <param name="Key">The group, such as a country or <c>25-34</c>; empty when the attribute is unknown.</param>
public sealed record BreakdownRow(string Key, long Registrations, long Verified, long Rejected, double VerificationRate)
{
    public static BreakdownRow Create(string key, long registrations, long verified, long rejected) =>
        new(key, registrations, verified, rejected, FunnelReport.Rate(verified, registrations));
}
