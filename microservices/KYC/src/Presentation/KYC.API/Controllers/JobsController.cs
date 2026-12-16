using System.Text.Json;
using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

/// <summary>The body of a <c>202 Accepted</c> for queued work.</summary>
public sealed record AcceptedJobResponse(Guid JobId);

/// <summary>The state of a background job.</summary>
/// <param name="Id">The job id.</param>
/// <param name="Kind">What the job does, for example <c>customers.create.v1</c>.</param>
/// <param name="Status"><c>Queued</c>, <c>Running</c>, <c>Succeeded</c>, <c>Failed</c> or <c>Cancelled</c>.</param>
/// <param name="Attempts">Attempts started so far.</param>
/// <param name="MaxAttempts">Attempts allowed before the job fails for good.</param>
/// <param name="CreatedAt">When the job was queued.</param>
/// <param name="StartedAt">When the first attempt started.</param>
/// <param name="FinishedAt">When the job succeeded or failed for good.</param>
/// <param name="NextAttemptAt">When a queued job becomes due (after a failed attempt: the retry time); null otherwise.</param>
/// <param name="Result">What a succeeded job produced, for example <c>{ "customerId": "…" }</c>.</param>
/// <param name="Error">Why the last attempt failed.</param>
public sealed record JobResponse(
    Guid Id,
    string Kind,
    string Status,
    int Attempts,
    int MaxAttempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? NextAttemptAt,
    JsonElement? Result,
    string? Error)
{
    public static JobResponse From(JobSnapshot job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return new JobResponse(
            job.Id.Value,
            job.Kind,
            job.Status.ToString(),
            job.Attempts,
            job.MaxAttempts,
            job.CreatedAt,
            job.StartedAt,
            job.FinishedAt,
            job.Status == JobStatus.Queued ? job.NextAttemptAt : null,
            job.Result,
            job.Error);
    }
}

/// <summary>
/// Background jobs. With auth on, the user who queued a job may poll it; an operator (<c>kyc:read</c> or
/// <c>kyc:review</c>) any job. Anyone else gets 403.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class JobsController(IJobStatusReader jobs, ICurrentCaller caller) : ControllerBase
{
    /// <summary>Gets the state of a background job, such as one queued by <c>POST /api/customers/async</c>.</summary>
    /// <response code="200">The job.</response>
    /// <response code="403">The job was queued by another user (and the caller is not an operator).</response>
    /// <response code="404">No job has this id (finished jobs are deleted after their retention period).</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<JobResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobs.GetAsync(new JobId(id), cancellationToken);

        if (job is null)
        {
            return Problem(detail: $"No job found by Id: {id}", statusCode: StatusCodes.Status404NotFound, title: "Resource not found.");
        }

        return caller.CanAccess(job.Owner)
            ? Ok(JobResponse.From(job))
            : Problem(statusCode: StatusCodes.Status403Forbidden, title: "You are not allowed to do this.");
    }

    /// <summary>Old address of <see cref="GetById"/>, kept for existing clients. Redirects permanently.</summary>
    [HttpGet("/api/customers/jobs/{id:guid}")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public IActionResult GetByLegacyRoute(Guid id) =>
        RedirectToActionPermanentPreserveMethod(nameof(GetById), routeValues: new { id });
}
