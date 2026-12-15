using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using FluentValidation;
using KYC.API.Http;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using MediatR;
using Mehedi.Hangfire.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CustomersController(IMediator mediator) : ControllerBase
{
    /// <summary>Registers a new customer and returns its id (HTTP 201).</summary>
    /// <response code="201">The customer was registered. The Location header points to the new resource.</response>
    /// <response code="400">The request is invalid. The body lists the failing fields.</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<CreatedCustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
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
    /// Queues the registration as a background (Hangfire) job and returns immediately (HTTP 202).
    /// The customer appears in <c>GET /api/customers</c> once the job has run.
    /// </summary>
    /// <response code="202">The job was queued. The body contains the Hangfire job id.</response>
    /// <response code="400">The request is invalid. Nothing was queued.</response>
    [HttpPost("async")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateAsync(
        [FromBody, Required] CreateCustomerCommand command,
        [FromServices] IValidator<CreateCustomerCommand> validator,
        CancellationToken cancellationToken)
    {
        // Validate up front: a queued job cannot report a validation failure back to the caller.
        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        var jobId = mediator.Enqueue(nameof(CreateCustomerCommand), command);

        return Accepted(new { jobId });
    }

    /// <summary>Gets a customer by id.</summary>
    /// <response code="200">The customer.</response>
    /// <response code="404">No customer has this id.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<CustomerQueryModel>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([Required] Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetCustomerByIdQuery(id), cancellationToken);

        return result.ToActionResult(this);
    }

    /// <summary>Lists all customers.</summary>
    /// <response code="200">The customers (possibly an empty list).</response>
    [HttpGet]
    [ProducesResponseType<IEnumerable<CustomerQueryModel>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetAllCustomerQuery(), cancellationToken);

        return result.ToActionResult(this);
    }

    /// <summary>
    /// Replaces a customer's details (HTTP 204). A verified or rejected customer goes back to pending verification.
    /// </summary>
    /// <response code="204">The details were saved (or were already current).</response>
    /// <response code="400">The request is invalid. The body lists the failing fields.</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer cannot be changed, for example because it was deleted.</response>
    [HttpPut("{id:guid}")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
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
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new DeleteCustomerCommand(id), cancellationToken);

        return result.ToActionResult(this, _ => NoContent());
    }

    /// <summary>Gets the status of a background job queued by <c>POST /api/customers/async</c>.</summary>
    /// <response code="200">The job's current Hangfire state.</response>
    [HttpGet("jobs/{jobId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetJobStatus([Required] string jobId) =>
        Ok(HangfireUtils.GetJobStatus(jobId));
}
