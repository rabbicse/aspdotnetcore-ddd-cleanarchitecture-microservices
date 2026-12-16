using FluentValidation;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>Marks a pending customer as rejected, with the reason.</summary>
public sealed record RejectCustomerCommand(Guid Id, string Reason) : IRequest<Result<Unit>>;

public sealed class RejectCustomerCommandValidator : AbstractValidator<RejectCustomerCommand>
{
    public RejectCustomerCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(Customer.MaxRejectionReasonLength);
    }
}

public sealed class RejectCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
    : IRequestHandler<RejectCustomerCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(RejectCustomerCommand request, CancellationToken cancellationToken) =>
        CustomerChange.ApplyAsync(
            repository, unitOfWork, request.Id,
            customer => customer.Reject(request.Reason, timeProvider),
            cancellationToken);
}
