using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Queries;
using KYC.Application.UseCases.Analytics.Repositories;
using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;

namespace KYC.Application.UnitTests;

public class AnalyticsQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly FixedTimeProvider Clock = new(Now);

    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    #region Period
    [Fact]
    public void Without_bounds_the_period_is_the_last_30_days()
    {
        var period = AnalyticsPeriod.Resolve(null, null, Clock);

        Assert.Equal(Now.UtcDateTime, period.To);
        Assert.Equal(Now.UtcDateTime.AddDays(-30), period.From);
    }

    [Fact]
    public void A_missing_from_is_30_days_before_to()
    {
        var period = AnalyticsPeriod.Resolve(null, Utc(2026, 3, 31), Clock);

        Assert.Equal(Utc(2026, 3, 1), period.From);
    }

    [Fact]
    public void Bounds_without_a_time_zone_are_taken_as_utc()
    {
        var period = AnalyticsPeriod.Resolve(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), Clock);

        Assert.Equal(DateTimeKind.Utc, period.From.Kind);
        Assert.Equal(Utc(2026, 1, 1), period.From);
        Assert.Equal(Utc(2026, 2, 1), period.To);
    }
    #endregion

    #region Validation
    [Fact]
    public void A_period_within_366_days_is_valid()
    {
        var validator = new GetFunnelQueryValidator(Clock);

        Assert.True(validator.Validate(new GetFunnelQuery(Utc(2025, 1, 1), Utc(2026, 1, 2))).IsValid);
        Assert.True(validator.Validate(new GetFunnelQuery()).IsValid);
    }

    [Fact]
    public void From_must_be_before_to()
    {
        var result = new GetDailyEventCountsQueryValidator(Clock).Validate(
            new GetDailyEventCountsQuery(Utc(2026, 2, 1), Utc(2026, 2, 1)));

        var error = Assert.Single(result.Errors);
        Assert.Equal("From", error.PropertyName);
        Assert.Contains("before", error.ErrorMessage);
    }

    [Fact]
    public void A_period_longer_than_366_days_is_refused()
    {
        var result = new GetVerificationTimeQueryValidator(Clock).Validate(
            new GetVerificationTimeQuery(Utc(2025, 1, 1), Utc(2026, 1, 3)));

        Assert.Contains(result.Errors, error => error.ErrorMessage.Contains("366"));
    }

    [Fact]
    public void A_from_in_the_future_without_a_to_is_refused()
    {
        Assert.False(new GetFunnelQueryValidator(Clock).Validate(new GetFunnelQuery(From: Utc(2027, 1, 1))).IsValid);
    }

    [Fact]
    public void A_breakdown_needs_a_known_dimension()
    {
        var validator = new GetBreakdownQueryValidator(Clock);

        Assert.True(validator.Validate(new GetBreakdownQuery(AnalyticsDimension.AgeBand)).IsValid);
        Assert.False(validator.Validate(new GetBreakdownQuery((AnalyticsDimension)42)).IsValid);
    }
    #endregion

    #region Handlers
    [Fact]
    public async Task The_funnel_is_read_for_the_resolved_period()
    {
        var analytics = Substitute.For<IKycAnalytics>();
        analytics.IsEnabled.Returns(true);
        var period = new AnalyticsPeriod(Utc(2026, 1, 1), Utc(2026, 2, 1));
        var report = FunnelReport.Create(period, 10, 6, 3);
        analytics.GetFunnelAsync(period, Arg.Any<CancellationToken>()).Returns(report);

        var result = await new AnalyticsQueryHandlers(analytics, Clock)
            .Handle(new GetFunnelQuery(Utc(2026, 1, 1), Utc(2026, 2, 1)), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Same(report, result.Value);
    }

    [Fact]
    public async Task A_breakdown_passes_its_dimension_on()
    {
        var analytics = Substitute.For<IKycAnalytics>();
        analytics.IsEnabled.Returns(true);
        IReadOnlyList<BreakdownRow> rows = [BreakdownRow.Create("25-34", 4, 1, 1)];
        analytics.GetBreakdownAsync(AnalyticsDimension.AgeBand, Arg.Any<AnalyticsPeriod>(), Arg.Any<CancellationToken>())
            .Returns(rows);

        var result = await new AnalyticsQueryHandlers(analytics, Clock)
            .Handle(new GetBreakdownQuery(AnalyticsDimension.AgeBand), CancellationToken.None);

        Assert.Same(rows, result.Value);
    }

    [Fact]
    public async Task Disabled_analytics_is_unavailable_and_not_queried()
    {
        var analytics = Substitute.For<IKycAnalytics>();
        analytics.IsEnabled.Returns(false);

        var result = await new AnalyticsQueryHandlers(analytics, Clock)
            .Handle(new GetDailyEventCountsQuery(), CancellationToken.None);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        await analytics.DidNotReceiveWithAnyArgs().GetDailyCountsAsync(default!, default);
    }
    #endregion

    #region Reports
    [Fact]
    public void The_verification_rate_is_verified_over_registrations()
    {
        var report = FunnelReport.Create(new AnalyticsPeriod(Utc(2026, 1, 1), Utc(2026, 2, 1)), 3, 2, 0);

        Assert.Equal(0.6667, report.VerificationRate);
        Assert.Equal(1, report.Pending);
    }

    [Fact]
    public void An_empty_funnel_has_a_zero_rate()
    {
        Assert.Equal(0, BreakdownRow.Create("", 0, 0, 0).VerificationRate);
    }
    #endregion
}
