using System.Collections.Concurrent;
using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Repositories;

namespace KYC.API.Tests;

/// <summary>Stands in for ClickHouse: returns canned reports and records the periods it was asked for.</summary>
public sealed class FakeKycAnalytics : IKycAnalytics
{
    public bool IsEnabled { get; set; } = true;

    /// <summary>The (method, period) of every call, newest last.</summary>
    public ConcurrentQueue<(string Method, AnalyticsPeriod Period)> Calls { get; } = new();

    public Task<FunnelReport> GetFunnelAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        Calls.Enqueue((nameof(GetFunnelAsync), period));
        return Task.FromResult(FunnelReport.Create(period, 10, 6, 3));
    }

    public Task<VerificationTimeReport> GetVerificationTimeAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        Calls.Enqueue((nameof(GetVerificationTimeAsync), period));
        return Task.FromResult(new VerificationTimeReport(period.From, period.To, 9, 3600, 1800, 7200));
    }

    public Task<IReadOnlyList<DailyEventCount>> GetDailyCountsAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        Calls.Enqueue((nameof(GetDailyCountsAsync), period));
        IReadOnlyList<DailyEventCount> rows =
        [
            new(DateOnly.FromDateTime(period.From), "Created", 4),
            new(DateOnly.FromDateTime(period.From), "Verified", 2),
        ];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(
        AnalyticsDimension dimension, AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        Calls.Enqueue(($"{nameof(GetBreakdownAsync)}:{dimension}", period));
        IReadOnlyList<BreakdownRow> rows = dimension == AnalyticsDimension.Country
            ? [BreakdownRow.Create("United Kingdom", 4, 2, 1), BreakdownRow.Create("", 1, 0, 0)]
            : [BreakdownRow.Create("25-34", 3, 1, 1)];
        return Task.FromResult(rows);
    }
}
