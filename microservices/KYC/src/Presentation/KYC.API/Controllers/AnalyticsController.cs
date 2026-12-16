using KYC.API.Http;
using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Queries;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

/// <summary>
/// KYC analytics from the ClickHouse fact table (no personal data). Every endpoint takes an optional UTC window
/// <c>[from, to)</c>: <c>to</c> defaults to now and <c>from</c> to 30 days before <c>to</c>; it may span at most 366 days.
/// Funnel, verification time and the breakdowns cover the customers <i>registered</i> in the window. Results are
/// eventually consistent with the customer API. 503 when analytics is not enabled.
/// </summary>
[ApiController]
[Authorize(Policy = "kyc:read")]
[Route("api/analytics")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
public class AnalyticsController(IMediator mediator) : ControllerBase
{
    /// <summary>Registrations in the window and how many were verified, rejected or are still pending.</summary>
    /// <response code="200">The funnel, with the verification rate (verified / registrations).</response>
    [HttpGet("funnel")]
    [ProducesResponseType<FunnelReport>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Funnel(DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        (await mediator.Send(new GetFunnelQuery(from, to), cancellationToken)).ToActionResult(this);

    /// <summary>Average, median and 95th percentile time from registration to the first decision, in seconds.</summary>
    /// <response code="200">The durations (null when no customer of the window has been decided yet).</response>
    [HttpGet("verification-time")]
    [ProducesResponseType<VerificationTimeReport>(StatusCodes.Status200OK)]
    public async Task<IActionResult> VerificationTime(DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        (await mediator.Send(new GetVerificationTimeQuery(from, to), cancellationToken)).ToActionResult(this);

    /// <summary>Event counts per UTC day and event type (Created, Updated, Verified, Rejected, Deleted).</summary>
    /// <response code="200">One entry per day and event type that had events, in date order.</response>
    [HttpGet("daily")]
    [ProducesResponseType<IReadOnlyList<DailyEventCount>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Daily(DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        (await mediator.Send(new GetDailyEventCountsQuery(from, to), cancellationToken)).ToActionResult(this);

    /// <summary>The funnel per country of the address given at registration (key "" when none was given).</summary>
    /// <response code="200">One entry per country, most registrations first.</response>
    [HttpGet("by-country")]
    [ProducesResponseType<IReadOnlyList<BreakdownRow>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ByCountry(DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        BreakdownAsync(AnalyticsDimension.Country, from, to, cancellationToken);

    /// <summary>The funnel per age band at registration (0-17, 18-24, 25-34, 35-44, 45-54, 55-64, 65+).</summary>
    /// <response code="200">One entry per age band, most registrations first.</response>
    [HttpGet("by-age-band")]
    [ProducesResponseType<IReadOnlyList<BreakdownRow>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ByAgeBand(DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        BreakdownAsync(AnalyticsDimension.AgeBand, from, to, cancellationToken);

    private async Task<IActionResult> BreakdownAsync(
        AnalyticsDimension dimension, DateTime? from, DateTime? to, CancellationToken cancellationToken) =>
        (await mediator.Send(new GetBreakdownQuery(dimension, from, to), cancellationToken)).ToActionResult(this);
}
