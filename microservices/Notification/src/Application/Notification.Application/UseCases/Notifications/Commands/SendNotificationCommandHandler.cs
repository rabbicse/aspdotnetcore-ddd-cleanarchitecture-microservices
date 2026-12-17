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
/// <item>Look the message up by its deduplication key (template and business fact, not the event id). Already
/// <see cref="NotificationStatus.Sent"/>: not sent again, even if the fact came under a new event id.</item>
/// <item>Otherwise start an attempt and record it <c>Sending</c> (commit) <b>before</b> the SMTP call, send with the
/// notification's stable <c>Message-ID</c>, then record <c>Sent</c> or the failure. Each record commits on its own
/// (<see cref="INotificationRepository"/>), so a failure later in the event's handling does not erase it.</item>
/// <item>A failed send is rethrown: the Kafka consumer retries the event with backoff and, after its last attempt,
/// dead-letters it to <c>notification.dlq</c>.</item>
/// </list>
/// <para>
/// The crash window: the mail server accepted the message and the process died before <c>Sent</c> was committed.
/// The retry finds the notification still <c>Sending</c> and cannot know whether the email went out. It sends it
/// again: <b>at least once</b>, by decision (a customer missing "your withdrawal failed" is worse than seeing it
/// twice), with the same <c>Message-ID</c> so a deduplicating server or mail client shows it once. It is logged as a
/// warning.
/// </para>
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
            .FindAsync(request.DeduplicationKey, cancellationToken)
            .ConfigureAwait(false);

        if (notification is { Status: NotificationStatus.Sent })
        {
            LogAlreadySent(logger, request.Template, request.SourceEventId, notification.Id);
            return SendNotificationOutcome.AlreadySent;
        }

        if (notification is null)
        {
            notification = CustomerNotification.Create(
                request.DeduplicationKey, request.SourceEventId, request.SourceEventName, request.CustomerId,
                request.Template, timeProvider.GetUtcNow());
            notification.BeginAttempt(timeProvider.GetUtcNow());
            await notifications.AddAsync(notification, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (notification.BeginAttempt(timeProvider.GetUtcNow()))
            {
                LogResendingUncertain(logger, request.Template, request.SourceEventId, notification.Id, notification.Attempts);
            }

            await notifications.UpdateAsync(notification, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await emailSender
                .SendAsync(
                    new EmailMessage(notification.Recipient, content.Subject, content.Text, content.Html, notification.MessageId),
                    cancellationToken)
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resending {Template} for event {EventId}: the previous attempt of notification {NotificationId} never finished, its outcome is unknown (attempt {Attempts}, same Message-ID)")]
    private static partial void LogResendingUncertain(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending {Template} for event {EventId} failed (notification {NotificationId}, attempt {Attempts})")]
    private static partial void LogSendFailed(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);
}
