using KYC.Application.UseCases.Analytics.DTOs;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Analytics.Queries;

/// <summary>An analytics query over an optional UTC window (see <see cref="AnalyticsPeriod.Resolve"/>).</summary>
public abstract record AnalyticsPeriodQuery(DateTime? From, DateTime? To);

/// <summary>Registrations in the period and how many of them were verified or rejected.</summary>
public sealed record GetFunnelQuery(DateTime? From = null, DateTime? To = null)
    : AnalyticsPeriodQuery(From, To), IRequest<Result<FunnelReport>>;

/// <summary>Average, median and 95th percentile time from registration to the first decision.</summary>
public sealed record GetVerificationTimeQuery(DateTime? From = null, DateTime? To = null)
    : AnalyticsPeriodQuery(From, To), IRequest<Result<VerificationTimeReport>>;

/// <summary>Event counts per UTC day and event type.</summary>
public sealed record GetDailyEventCountsQuery(DateTime? From = null, DateTime? To = null)
    : AnalyticsPeriodQuery(From, To), IRequest<Result<IReadOnlyList<DailyEventCount>>>;

/// <summary>The funnel of the period's registrations, grouped by country or age band.</summary>
public sealed record GetBreakdownQuery(AnalyticsDimension Dimension, DateTime? From = null, DateTime? To = null)
    : AnalyticsPeriodQuery(From, To), IRequest<Result<IReadOnlyList<BreakdownRow>>>;
