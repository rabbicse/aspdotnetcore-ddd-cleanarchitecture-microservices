using Mehedi.Mediator;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Commands;

/// <summary>
/// Send <paramref name="Template"/> to a customer because of an event, once per business fact: the template and
/// <paramref name="Reference"/> make the notification's <see cref="DeduplicationKey"/> (not the event id).
/// </summary>
/// <param name="Reference">
/// The business fact the message tells about (the wallet, top-up, transfer or withdrawal id; for a KYC rejection the
/// customer and the time of the rejection).
/// </param>
public sealed record SendNotificationCommand(
    string Reference,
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

    /// <summary>
    /// It had been sent before (a redelivery, the same fact under another event id, or a retry after a half-done
    /// fan-out); nothing was sent.
    /// </summary>
    AlreadySent = 2,
}
