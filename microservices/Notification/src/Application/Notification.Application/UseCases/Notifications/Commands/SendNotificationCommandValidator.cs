using FluentValidation;
using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Commands;

public sealed class SendNotificationCommandValidator : AbstractValidator<SendNotificationCommand>
{
    public SendNotificationCommandValidator()
    {
        RuleFor(command => command.Reference).NotEmpty().MaximumLength(DeduplicationKey.MaxReferenceLength);
        RuleFor(command => command.SourceEventId).NotEmpty();
        RuleFor(command => command.SourceEventName).NotEmpty().MaximumLength(CustomerNotification.MaxEventNameLength);
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.Template).IsInEnum();
        RuleFor(command => command.Data).NotNull();
        RuleFor(command => command.Data.Amount).GreaterThanOrEqualTo(0).When(command => command.Data is not null);
    }
}
