using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Repositories;

namespace KYC.Analytics.ClickHouse.Infrastructure.Storage;

/// <summary>Stands in for analytics when <c>Analytics:Enabled</c> is false. The query handlers answer 503 and never call it.</summary>
public sealed class DisabledKycAnalytics : IKycAnalytics
{
    public bool IsEnabled => false;

    public Task<FunnelReport> GetFunnelAsync(AnalyticsPeriod period, CancellationToken cancellationToken) =>
        throw Disabled();

    public Task<VerificationTimeReport> GetVerificationTimeAsync(AnalyticsPeriod period, CancellationToken cancellationToken) =>
        throw Disabled();

    public Task<IReadOnlyList<DailyEventCount>> GetDailyCountsAsync(AnalyticsPeriod period, CancellationToken cancellationToken) =>
        throw Disabled();

    public Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(
        AnalyticsDimension dimension, AnalyticsPeriod period, CancellationToken cancellationToken) =>
        throw Disabled();

    private static InvalidOperationException Disabled() => new("Analytics is not enabled (Analytics:Enabled=false).");
}
