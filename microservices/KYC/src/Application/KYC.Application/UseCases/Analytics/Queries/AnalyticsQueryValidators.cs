using FluentValidation;
using KYC.Application.UseCases.Analytics.DTOs;

namespace KYC.Application.UseCases.Analytics.Queries;

/// <summary>
/// The window of an analytics query, after defaults are applied, must start before it ends and span at most
/// <see cref="AnalyticsPeriod.MaxLength"/>. A failure is a 400 like any other validation error.
/// </summary>
public abstract class AnalyticsPeriodValidator<TQuery> : AbstractValidator<TQuery>
    where TQuery : AnalyticsPeriodQuery
{
    protected AnalyticsPeriodValidator(TimeProvider clock)
    {
        RuleFor(query => AnalyticsPeriod.Resolve(query.From, query.To, clock))
            .Must(period => period.From < period.To)
            .OverridePropertyName(nameof(AnalyticsPeriodQuery.From))
            .WithMessage("'from' must be before 'to'.")
            .Must(period => period.To - period.From <= AnalyticsPeriod.MaxLength)
            .WithMessage($"The period cannot be longer than {AnalyticsPeriod.MaxLength.TotalDays:0} days.");
    }
}

public sealed class GetFunnelQueryValidator(TimeProvider clock) : AnalyticsPeriodValidator<GetFunnelQuery>(clock);

public sealed class GetVerificationTimeQueryValidator(TimeProvider clock)
    : AnalyticsPeriodValidator<GetVerificationTimeQuery>(clock);

public sealed class GetDailyEventCountsQueryValidator(TimeProvider clock)
    : AnalyticsPeriodValidator<GetDailyEventCountsQuery>(clock);

public sealed class GetBreakdownQueryValidator : AnalyticsPeriodValidator<GetBreakdownQuery>
{
    public GetBreakdownQueryValidator(TimeProvider clock) : base(clock)
    {
        RuleFor(query => query.Dimension).IsInEnum();
    }
}
