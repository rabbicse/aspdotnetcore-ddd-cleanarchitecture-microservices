using System.Text.Json.Serialization;
using FluentValidation;
using KYC.Application.Abstractions.Identity;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// Replaces a customer's details. A verified or rejected customer goes back to pending verification. A customer
/// (no operator permission) may update only their own record.
/// </summary>
public class UpdateCustomerCommand : CustomerDetailsCommand, IRequest<Result<Unit>>
{
    /// <summary>The customer to update. Taken from the route, not the body.</summary>
    [JsonIgnore]
    public Guid Id { get; set; }
}

public sealed class UpdateCustomerCommandValidator : CustomerDetailsValidator<UpdateCustomerCommand>
{
    public UpdateCustomerCommandValidator(TimeProvider timeProvider) : base(timeProvider) =>
        RuleFor(command => command.Id).NotEmpty();
}

public sealed class UpdateCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ICurrentCaller caller)
    : IRequestHandler<UpdateCustomerCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(UpdateCustomerCommand request, CancellationToken cancellationToken)
    {
        // Built before loading: invalid details are the caller's mistake, not a conflict with the customer's state.
        var name = request.ToName();
        var dateOfBirth = request.ToDateOfBirth(timeProvider);
        var address = request.ToAddress();

        return CustomerChange.ApplyAsync(
            repository, unitOfWork, request.Id,
            customer => customer.UpdateDetails(name, dateOfBirth, address, timeProvider),
            cancellationToken,
            caller);
    }
}
