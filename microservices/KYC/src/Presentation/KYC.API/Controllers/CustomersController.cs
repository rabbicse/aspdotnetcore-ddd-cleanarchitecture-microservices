using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using FluentValidation;
using KYC.API.Http;
using KYC.Application.Abstractions.Idempotency;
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
    /// <param name="command">The customer to register.</param>
    /// <param name="idempotencyKey">
    /// Optional key (1 to 200 characters), scoped to the caller. Retrying with the same key and body returns the first
    /// 201 again (with <c>Idempotency-Replayed: true</c>) and registers nobody twice.
    /// </param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="201">The customer was registered (or replayed). The Location header points to the new resource.</response>
    /// <response code="400">The request or the idempotency key is invalid. The body lists the failing fields.</response>
    /// <response code="409">The caller already has a customer record (auth on only), or a request with the same key is in progress.</response>
    /// <response code="422">The idempotency key was used before for a different request.</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<CreatedCustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Create(
        [FromBody, Required] CreateCustomerCommand command,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        command.IdempotencyKey = idempotencyKey;
        var result = await mediator.Send(command, cancellationToken);

        return result.ToIdempotentActionResult(this, created =>
            CreatedAtAction(nameof(GetById), new { id = created.Id }, created));
    }

    /// <summary>
    /// Queues the registration as a background job and returns immediately (HTTP 202). The Location header points to
    /// <c>GET /api/jobs/{id}</c>, whose result carries the customer id once the job has run.
    /// </summary>
    /// <param name="command">The customer to register.</param>
    /// <param name="idempotencyKey">
    /// Optional key (1 to 200 characters), scoped to the caller. Retrying with the same key and body returns the job
    /// queued the first time (same job id, <c>Idempotency-Replayed: true</c>) instead of registering the customer twice.
    /// </param>
    /// <response code="202">The job was queued (or replayed: it already existed for this idempotency key).</response>
    /// <response code="400">The request or the idempotency key is invalid. Nothing was queued.</response>
    /// <response code="422">The idempotency key was used before for a different request. Nothing was queued.</response>
    [HttpPost("async")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<AcceptedJobResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreateAsync(
        [FromBody, Required] CreateCustomerCommand command,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        [FromServices] IValidator<CreateCustomerCommand> validator,
        [FromServices] IJobScheduler scheduler,
        [FromServices] ICurrentCaller caller,
        CancellationToken cancellationToken)
    {
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        // Validate up front: a queued job cannot report a validation failure back to the caller.
        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        // The job runs without the request, so it carries the owner; the job itself is the caller's to poll.
        // The job row is the idempotency record: key, payload hash and job are stored in one statement.
        var queued = await scheduler.EnqueueAsync(
            new CreateCustomerJob(command, caller.UserId), idempotencyKey, caller.UserId, cancellationToken);

        switch (queued.Outcome)
        {
            case JobEnqueueOutcome.KeyReused:
                return Problem(
                    detail: IdempotencyMessages.KeyReused,
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    title: "The idempotency key does not match the request.");
            case JobEnqueueOutcome.Existing:
                Response.Headers[IdempotencyKeyHeader.ReplayedHeader] = "true";
                break;
        }

        return AcceptedAtAction(
            nameof(JobsController.GetById), "Jobs", new { id = queued.Id.Value }, new AcceptedJobResponse(queued.Id.Value));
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

    /// <summary>Marks a pending customer as verified (HTTP 204). Repeating it on a verified customer changes nothing.</summary>
    /// <response code="204">The customer is verified (now, or already was: no new event).</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer is rejected or was deleted.</response>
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

    /// <summary>
    /// Marks a pending customer as rejected, with the reason (HTTP 204). Repeating it with the same reason changes nothing.
    /// </summary>
    /// <response code="204">The customer is rejected (now, or already was for this reason: no new event).</response>
    /// <response code="400">The reason is missing or too long.</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer is verified, rejected for another reason, or was deleted.</response>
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

    /// <summary>Deletes a customer (HTTP 204). It disappears from every query. Repeating it changes nothing.</summary>
    /// <response code="204">The customer is deleted (now, or already was: no new event).</response>
    /// <response code="404">No customer has this id.</response>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "kyc:review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new DeleteCustomerCommand(id), cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }
}
