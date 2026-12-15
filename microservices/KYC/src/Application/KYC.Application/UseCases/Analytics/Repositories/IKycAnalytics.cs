using KYC.Application.UseCases.Analytics.DTOs;

namespace KYC.Application.UseCases.Analytics.Repositories;

/// <summary>
/// Port to the analytics store, a fact table of customer events that holds no personal data. Results are eventually
/// consistent with the write model (the feed is asynchronous and best effort).
/// </summary>
public interface IKycAnalytics
{
    /// <summary>False when analytics is switched off (<c>Analytics:Enabled=false</c>); every query then answers 503.</summary>
    bool IsEnabled { get; }

    Task<FunnelReport> GetFunnelAsync(AnalyticsPeriod period, CancellationToken cancellationToken);

    Task<VerificationTimeReport> GetVerificationTimeAsync(AnalyticsPeriod period, CancellationToken cancellationToken);

    Task<IReadOnlyList<DailyEventCount>> GetDailyCountsAsync(AnalyticsPeriod period, CancellationToken cancellationToken);

    Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(
        AnalyticsDimension dimension, AnalyticsPeriod period, CancellationToken cancellationToken);
}
