using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using FluentValidation;
using KYC.API.Http;
using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Jobs;
using KYC.Application.UseCases.Customers.Queries;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

/// <summary>
/// Customers. With auth on (docs/api.md) every endpoint needs a Chabi access token; list, verify, reject and delete
/// also need the operator permissions <c>kyc:read</c> or <c>kyc:review</c>. A customer (a token without them) owns the
/// customer it registers and may read and update only that one.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class CustomersController(IMediator mediator) : ControllerBase
{
    /// <summary>Registers a new customer and returns its id (HTTP 201).</summary>
    /// <response code="201">The customer was registered. The Location header points to the new resource.</response>
    /// <response code="400">The request is invalid. The body lists the failing fields.</response>
    /// <response code="409">The caller already has a customer record (auth on only).</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<CreatedCustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Create(
        [FromBody, Required] CreateCustomerCommand command,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(command, cancellationToken);

        return result.ToActionResult(this, created =>
            CreatedAtAction(nameof(GetById), new { id = created.Id }, created));
    }

    /// <summary>
    /// Queues the registration as a background job and returns immediately (HTTP 202). The Location header points to
    /// <c>GET /api/jobs/{id}</c>, whose result carries the customer id once the job has run.
    /// </summary>
    /// <param name="command">The customer to register.</param>
    /// <param name="idempotencyKey">
    /// Optional key (at most 200 characters). Retrying with the same key returns the job queued the first time
    /// instead of registering the customer twice.
    /// </param>
    /// <response code="202">The job was queued (or already existed for this idempotency key).</response>
    /// <response code="400">The request or the idempotency key is invalid. Nothing was queued.</response>
    [HttpPost("async")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<AcceptedJobResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateAsync(
        [FromBody, Required] CreateCustomerCommand command,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        [FromServices] IValidator<CreateCustomerCommand> validator,
        [FromServices] IJobScheduler scheduler,
        [FromServices] ICurrentCaller caller,
        CancellationToken cancellationToken)
    {
        if (idempotencyKey is not null && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxIdempotencyKeyLength))
        {
            ModelState.AddModelError(IdempotencyKeyHeader, $"The idempotency key must be 1 to {MaxIdempotencyKeyLength} characters.");
            return ValidationProblem(ModelState);
        }

        // Validate up front: a queued job cannot report a validation failure back to the caller.
        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        // The job runs without the request, so it carries the owner; the job itself is the caller's to poll.
        var jobId = await scheduler.EnqueueAsync(
            new CreateCustomerJob(command, caller.UserId), idempotencyKey, caller.UserId, cancellationToken);

        return AcceptedAtAction(
            nameof(JobsController.GetById), "Jobs", new { id = jobId.Value }, new AcceptedJobResponse(jobId.Value));
    }

    /// <summary>Gets the caller's own customer: the one registered with the caller's token.</summary>
    /// <remarks>Eventually consistent like every read: a customer registered a moment ago may not be found yet.</remarks>
    /// <response code="200">The caller's customer.</response>
    /// <response code="404">The caller has no customer (or auth is off, so there is no caller).</response>
    [HttpGet("me")]
    [ProducesResponseType<CustomerQueryModel>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetMyCustomerQuery(), cancellationToken);

        return result.ToActionResult(this);
    }

    /// <summary>Gets a customer by id.</summary>
    /// <response code="200">The customer.</response>
    /// <response code="403">The customer belongs to another user (and the caller is not an operator).</response>
    /// <response code="404">No customer has this id.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<CustomerQueryModel>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([Required] Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetCustomerByIdQuery(id), cancellationToken);

        return result.ToActionResult(this);
    }

    /// <summary>Lists the customers one page at a time, in a stable order (by id).</summary>
    /// <param name="page">1-based page number (default 1, at most 100,000).</param>
    /// <param name="pageSize">Customers per page, 1 to 100 (default 20).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">One page of customers (possibly empty) with the total number of customers.</response>
    /// <response code="400">A parameter is out of range. The body lists the failing fields.</response>
    [HttpGet]
    [Authorize(Policy = "kyc:read")]
    [ProducesResponseType<CustomerPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetAll(
        [FromQuery] int page = GetAllCustomerQuery.DefaultPage,
        [FromQuery] int pageSize = GetAllCustomerQuery.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetAllCustomerQuery(page, pageSize), cancellationToken);

        return result.ToActionResult(this);
    }

    /// <summary>
    /// Replaces a customer's details (HTTP 204). A verified or rejected customer goes back to pending verification.
    /// </summary>
    /// <response code="204">The details were saved (or were already current).</response>
    /// <response code="400">The request is invalid. The body lists the failing fields.</response>
    /// <response code="403">The customer belongs to another user (and the caller is not an operator).</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer cannot be changed, for example because it was deleted.</response>
    [HttpPut("{id:guid}")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody, Required] UpdateCustomerCommand command,
        CancellationToken cancellationToken)
    {
        command.Id = id;
        var result = await mediator.Send(command, cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }

    /// <summary>Marks a pending customer as verified (HTTP 204).</summary>
    /// <response code="204">The customer is verified.</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer is not pending (already verified or rejected) or was deleted.</response>
    [HttpPost("{id:guid}/verify")]
    [Authorize(Policy = "kyc:review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Verify(Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new VerifyCustomerCommand(id), cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }

    /// <summary>Marks a pending customer as rejected, with the reason (HTTP 204).</summary>
    /// <response code="204">The customer is rejected.</response>
    /// <response code="400">The reason is missing or too long.</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer is not pending (already verified or rejected) or was deleted.</response>
    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = "kyc:review")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reject(
        Guid id,
        [FromBody, Required] RejectCustomerRequest request,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new RejectCustomerCommand(id, request.Reason), cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }

    /// <summary>Deletes a customer (HTTP 204). It disappears from every query.</summary>
    /// <response code="204">The customer is deleted.</response>
    /// <response code="404">No customer has this id (or it was already deleted).</response>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "kyc:review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new DeleteCustomerCommand(id), cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }

    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 200;
}
