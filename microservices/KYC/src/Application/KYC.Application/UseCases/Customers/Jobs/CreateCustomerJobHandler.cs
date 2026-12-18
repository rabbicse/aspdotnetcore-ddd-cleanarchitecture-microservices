using FluentValidation;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.Abstractions.Jobs;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Jobs;

/// <summary>
/// Runs a queued registration through the same pipeline as <c>POST /api/customers</c> (logging, validation, handler).
/// Invalid input and broken business rules fail the job for good; a failed save is retried.
/// </summary>
/// <remarks>
/// Jobs run at least once: a worker can die after the customer was committed but before the job was marked succeeded,
/// and the job then runs again. The registration therefore carries the idempotency key <c>job:{jobId}</c> (scoped by
/// the owner, stored with the registration, which gets the id derived from it), so a repeat finds the first run's answer and succeeds
/// with the same customer id instead of registering a second customer or failing on "already have one".
/// </remarks>
public sealed class CreateCustomerJobHandler(ISender sender) : IJobHandler<CreateCustomerJob>
{
    /// <summary>The idempotency key a job's registration is stored under.</summary>
    public static string IdempotencyKeyFor(JobId jobId) => $"job:{jobId.Value:D}";

    public async Task<JobResult> HandleAsync(
        CreateCustomerJob payload,
        JobContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            // The job runs as the service, not as the user: the owner recorded at enqueue time is the one that counts.
            payload.Customer.OwnerId = payload.OwnerId;
            payload.Customer.IdempotencyKey = IdempotencyKeyFor(context.JobId);
            var result = await sender.Send(payload.Customer, cancellationToken);
            if (result.IsSuccess && result.Value.Outcome == IdempotentOutcome.KeyReused)
            {
                // Cannot happen for a stored payload (it never changes); refuse rather than guess.
                return JobResult.Permanent(IdempotencyMessages.KeyReused);
            }

            return result.ToJobResult(created => new CreateCustomerJobResult(created.Body!.Id));
        }
        catch (ValidationException exception)
        {
            // Validator messages are written for callers and name fields, not values.
            return JobResult.Permanent(string.Join(" ", exception.Errors.Select(error => error.ErrorMessage).Distinct()));
        }
        catch (DomainException exception)
        {
            return JobResult.Permanent(exception.Message);
        }
    }
}
