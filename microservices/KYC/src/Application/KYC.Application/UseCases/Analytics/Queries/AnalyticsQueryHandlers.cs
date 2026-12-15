using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Repositories;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Analytics.Queries;

/// <summary>
/// Answers the analytics queries from <see cref="IKycAnalytics"/>. When analytics is switched off the answer is
/// <c>Unavailable</c> (503), not an error: the rest of the service works without it.
/// </summary>
public sealed class AnalyticsQueryHandlers(IKycAnalytics analytics, TimeProvider clock)
    : IRequestHandler<GetFunnelQuery, Result<FunnelReport>>,
      IRequestHandler<GetVerificationTimeQuery, Result<VerificationTimeReport>>,
      IRequestHandler<GetDailyEventCountsQuery, Result<IReadOnlyList<DailyEventCount>>>,
      IRequestHandler<GetBreakdownQuery, Result<IReadOnlyList<BreakdownRow>>>
{
    public const string DisabledMessage = "Analytics is not enabled.";

    public Task<Result<FunnelReport>> Handle(GetFunnelQuery request, CancellationToken cancellationToken) =>
        RunAsync(request, period => analytics.GetFunnelAsync(period, cancellationToken));

    public Task<Result<VerificationTimeReport>> Handle(
        GetVerificationTimeQuery request, CancellationToken cancellationToken) =>
        RunAsync(request, period => analytics.GetVerificationTimeAsync(period, cancellationToken));

    public Task<Result<IReadOnlyList<DailyEventCount>>> Handle(
        GetDailyEventCountsQuery request, CancellationToken cancellationToken) =>
        RunAsync(request, period => analytics.GetDailyCountsAsync(period, cancellationToken));

    public Task<Result<IReadOnlyList<BreakdownRow>>> Handle(
        GetBreakdownQuery request, CancellationToken cancellationToken) =>
        RunAsync(request, period => analytics.GetBreakdownAsync(request.Dimension, period, cancellationToken));

    private async Task<Result<T>> RunAsync<T>(AnalyticsPeriodQuery request, Func<AnalyticsPeriod, Task<T>> query)
    {
        if (!analytics.IsEnabled)
        {
            return Result<T>.Unavailable(DisabledMessage);
        }

        var period = AnalyticsPeriod.Resolve(request.From, request.To, clock);
        return Result<T>.Success(await query(period));
    }
}
