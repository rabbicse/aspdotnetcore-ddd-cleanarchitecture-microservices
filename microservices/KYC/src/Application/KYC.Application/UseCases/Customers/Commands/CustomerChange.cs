using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// The shape of every use case that changes an existing customer: load the aggregate, ask it to change,
/// save. A missing customer is a 404; a business rule the aggregate refuses is a 409 with the domain's message.
/// </summary>
internal static class CustomerChange
{
    public static async Task<Result<Unit>> ApplyAsync(
        ICustomerRepository repository,
        IUnitOfWork unitOfWork,
        Guid customerId,
        Action<Customer> change,
        CancellationToken cancellationToken)
    {
        var customer = await repository.GetByIdAsync(customerId, cancellationToken);
        if (customer is null)
        {
            return Result<Unit>.NotFound($"No customer found by Id: {customerId}");
        }

        try
        {
            change(customer);
        }
        catch (DomainException rejected)
        {
            return Result<Unit>.Conflict(rejected.Message);
        }

        return await unitOfWork.SaveChangesAsync(cancellationToken)
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Error("The customer could not be saved.");
    }
}
