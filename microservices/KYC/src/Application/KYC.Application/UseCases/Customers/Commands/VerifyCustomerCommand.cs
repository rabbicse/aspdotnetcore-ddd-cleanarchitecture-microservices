using FluentValidation;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>Marks a pending customer as verified. Verifying a verified customer again changes nothing (204, no event).</summary>
public sealed record VerifyCustomerCommand(Guid Id) : IRequest<Result<Unit>>;

public sealed class VerifyCustomerCommandValidator : AbstractValidator<VerifyCustomerCommand>
{
    public VerifyCustomerCommandValidator() => RuleFor(command => command.Id).NotEmpty();
}

public sealed class VerifyCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
    : IRequestHandler<VerifyCustomerCommand, Result<Unit>>
{
    public Task<Result<Unit>> Handle(VerifyCustomerCommand request, CancellationToken cancellationToken) =>
        CustomerChange.ApplyAsync(
            repository, unitOfWork, request.Id,
            customer => customer.Verify(timeProvider),
            cancellationToken);
}
