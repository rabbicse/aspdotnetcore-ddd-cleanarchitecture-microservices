using Mehedi.Mediator;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Commands;

/// <summary>
/// Send <paramref name="Template"/> to a customer because of an event, at most once per
/// <c>(SourceEventId, CustomerId, Template)</c>.
/// </summary>
public sealed record SendNotificationCommand(
    Guid SourceEventId,
    string SourceEventName,
    Guid CustomerId,
    NotificationTemplate Template,
    TemplateData Data) : IRequest<SendNotificationOutcome>;

/// <summary>What <see cref="SendNotificationCommand"/> did.</summary>
public enum SendNotificationOutcome
{
    /// <summary>The email was sent now.</summary>
    Sent = 1,

    /// <summary>It had been sent before (a redelivery, or a retry after a half-done fan-out); nothing was sent.</summary>
    AlreadySent = 2,
}
