using FluentValidation;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Domain.ValueObjects;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// Input rules shared by every command that carries customer details. They mirror the domain's value objects so
/// a client gets every problem at once as a 400, before the domain is asked.
/// </summary>
public abstract class CustomerDetailsValidator<TCommand> : AbstractValidator<TCommand>
    where TCommand : CustomerDetailsCommand
{
    protected CustomerDetailsValidator(TimeProvider timeProvider)
    {
        RuleFor(command => command.FirstName)
            .NotEmpty()
            .MaximumLength(PersonName.MaxLength);

        RuleFor(command => command.LastName)
            .NotEmpty()
            .MaximumLength(PersonName.MaxLength);

        RuleFor(command => command.Dob)
            .Must(dob => DateOnly.FromDateTime(dob) <= DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime))
            .WithMessage("Date of birth cannot be in the future.")
            .Must(dob => DateOnly.FromDateTime(dob) >= DateOfBirth.Minimum)
            .WithMessage($"Date of birth cannot be before {DateOfBirth.Minimum:yyyy-MM-dd}.");

        When(command => command.CustomerAddress is not null, () =>
            RuleFor(command => command.CustomerAddress!).SetValidator(new AddressRequestValidator()));
    }
}

public sealed class CreateCustomerCommandValidator : CustomerDetailsValidator<CreateCustomerCommand>
{
    public CreateCustomerCommandValidator(TimeProvider timeProvider) : base(timeProvider) =>
        RuleFor(command => command.IdempotencyKey)
            .Must(IdempotencyKeys.IsValid)
            .When(command => command.IdempotencyKey is not null)
            .OverridePropertyName("Idempotency-Key")
            .WithMessage($"The idempotency key must be 1 to {IdempotencyKeys.MaxLength} characters.");
}

public class AddressRequestValidator : AbstractValidator<AddressRequest>
{
    public const int MaxLength = 200;

    public AddressRequestValidator()
    {
        RuleFor(address => address.Street).MaximumLength(MaxLength);
        RuleFor(address => address.City).MaximumLength(MaxLength);
        RuleFor(address => address.State).MaximumLength(MaxLength);
        RuleFor(address => address.Country).MaximumLength(MaxLength);
        RuleFor(address => address.ZipCode).MaximumLength(MaxLength);
    }
}
