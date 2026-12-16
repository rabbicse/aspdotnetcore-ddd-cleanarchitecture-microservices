using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Notification.Application.Abstractions.Email;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Commands;

/// <summary>
/// Renders the template, sends the email and records the outcome in the notifications log.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>Render first: a template that cannot be rendered fails before anything is recorded.</item>
/// <item>A notification already <see cref="NotificationStatus.Sent"/> is not sent again.</item>
/// <item>Otherwise record it (<c>Pending</c>), send, and record <c>Sent</c> or the failure. Each record commits on its
/// own (<see cref="INotificationRepository"/>), so a failure later in the event's handling does not erase it.</item>
/// <item>A failed send is rethrown: the Kafka consumer retries the event with backoff and, after its last attempt,
/// dead-letters it to <c>notification.dlq</c>.</item>
/// </list>
/// Only ids are logged, never the address or the content.
/// </remarks>
public sealed partial class SendNotificationCommandHandler(
    INotificationRepository notifications,
    IEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<SendNotificationCommandHandler> logger)
    : IRequestHandler<SendNotificationCommand, SendNotificationOutcome>
{
    public async Task<SendNotificationOutcome> Handle(SendNotificationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var content = NotificationTemplates.Render(request.Template, request.Data);

        var notification = await notifications
            .FindAsync(request.SourceEventId, request.CustomerId, request.Template, cancellationToken)
            .ConfigureAwait(false);

        if (notification is { Status: NotificationStatus.Sent })
        {
            LogAlreadySent(logger, request.Template, request.SourceEventId, notification.Id);
            return SendNotificationOutcome.AlreadySent;
        }

        if (notification is null)
        {
            notification = CustomerNotification.Create(
                request.SourceEventId, request.SourceEventName, request.CustomerId, request.Template, timeProvider.GetUtcNow());
            await notifications.AddAsync(notification, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await emailSender
                .SendAsync(new EmailMessage(notification.Recipient, content.Subject, content.Text, content.Html), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notification.RecordFailure($"{exception.GetType().Name}: {exception.Message}", timeProvider.GetUtcNow());
            // Record the failure even if the consumer is stopping; the exception is what matters to the caller.
            await notifications.UpdateAsync(notification, CancellationToken.None).ConfigureAwait(false);
            LogSendFailed(logger, request.Template, request.SourceEventId, notification.Id, notification.Attempts);
            throw;
        }

        notification.RecordSent(timeProvider.GetUtcNow());
        // The email is out: record it even if the consumer is stopping, or a retry would send it again.
        await notifications.UpdateAsync(notification, CancellationToken.None).ConfigureAwait(false);
        LogSent(logger, request.Template, request.SourceEventId, notification.Id, notification.Attempts);
        return SendNotificationOutcome.Sent;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent {Template} for event {EventId} (notification {NotificationId}, attempt {Attempts})")]
    private static partial void LogSent(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped {Template} for event {EventId}: notification {NotificationId} was already sent")]
    private static partial void LogAlreadySent(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending {Template} for event {EventId} failed (notification {NotificationId}, attempt {Attempts})")]
    private static partial void LogSendFailed(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);
}
