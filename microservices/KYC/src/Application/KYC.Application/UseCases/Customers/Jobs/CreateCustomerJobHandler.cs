using FluentValidation;
using KYC.Application.Abstractions.Jobs;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Jobs;

/// <summary>
/// Runs a queued registration through the same pipeline as <c>POST /api/customers</c> (logging, validation, handler).
/// Invalid input and broken business rules fail the job for good; a failed save is retried.
/// </summary>
public sealed class CreateCustomerJobHandler(ISender sender) : IJobHandler<CreateCustomerJob>
{
    public async Task<JobResult> HandleAsync(
        CreateCustomerJob payload,
        JobContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        try
        {
            // The job runs as the service, not as the user: the owner recorded at enqueue time is the one that counts.
            payload.Customer.OwnerId = payload.OwnerId;
            var result = await sender.Send(payload.Customer, cancellationToken);
            return result.ToJobResult(created => new CreateCustomerJobResult(created.Id));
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
