using KYC.Application.UseCases.Customers.DTOs;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Microsoft.Extensions.Logging;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// Creates a customer: persists the aggregate. Saving also stores the integration event in the outbox, in the same
/// transaction, and projects the domain events into the read model (see the unit of work).
/// </summary>
/// <remarks>
/// Input is validated by <see cref="Behaviors.ValidationBehavior{TRequest, TResponse}"/> before this handler runs.
/// </remarks>
public sealed class CreateCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    ILogger<CreateCustomerCommandHandler> logger,
    TimeProvider timeProvider)
    : IRequestHandler<CreateCustomerCommand, Result<CreatedCustomerResponse>>
{
    public async Task<Result<CreatedCustomerResponse>> Handle(
        CreateCustomerCommand request,
        CancellationToken cancellationToken)
    {
        // Registering raises CustomerCreatedDomainEvent; the unit of work turns it into the outbox message and the projection.
        var customer = Customer.Register(
            request.ToName(), request.ToDateOfBirth(timeProvider), request.ToAddress(), timeProvider);

        await repository.AddAsync(customer, cancellationToken);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved)
        {
            logger.LogError("Customer {CustomerId} could not be saved.", customer.Id);
            return Result<CreatedCustomerResponse>.Error("The customer could not be saved.");
        }

        return Result<CreatedCustomerResponse>.Success(
            new CreatedCustomerResponse(customer.Id), "Successfully registered!");
    }
}
