using FluentValidation;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// Deletes a customer (soft delete: the record is kept, but no longer loaded or listed). Deleting a customer that is
/// already deleted succeeds again (204) and changes nothing, so a retried DELETE gets the same answer.
/// </summary>
public sealed record DeleteCustomerCommand(Guid Id) : IRequest<Result<Unit>>;

public sealed class DeleteCustomerCommandValidator : AbstractValidator<DeleteCustomerCommand>
{
    public DeleteCustomerCommandValidator() => RuleFor(command => command.Id).NotEmpty();
}

public sealed class DeleteCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
    : IRequestHandler<DeleteCustomerCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(DeleteCustomerCommand request, CancellationToken cancellationToken) =>
        CustomerChange.ApplyAsync(
            repository, unitOfWork, request.Id,
            customer => customer.Delete(timeProvider),
            cancellationToken,
            includeDeleted: true);
}
