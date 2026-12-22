using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Notification.Application.Abstractions.Email;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;

namespace Notification.Application.UseCases.Notifications.Commands;

/// <summary>
/// Renders the template, sends the email and records the outcome in the notifications log.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>Render first: a template that cannot be rendered fails before anything is recorded.</item>
/// <item>Look the message up by its <see cref="DeduplicationKey"/> (template and business fact, not the event id), or
/// create it. The aggregate decides whether an attempt is needed (<see cref="CustomerNotification.TryBeginAttempt"/>):
/// already <see cref="NotificationStatus.Sent"/> is not sent again, even if the fact came under a new event id.</item>
/// <item>Otherwise record the attempt <c>Sending</c> (commit) <b>before</b> the SMTP call, send with the
/// notification's stable <c>Message-ID</c>, then record <c>Sent</c> or the failure. Each record commits on its own
/// (<see cref="INotificationRepository"/>), so a failure later in the event's handling does not erase it.</item>
/// <item>A failed send is rethrown: the Kafka consumer retries the event with backoff and, after its last attempt,
/// dead-letters it to <c>notification.dlq</c>.</item>
/// <item>Two workers that start an attempt on the same notification at once (both loaded it <c>Failed</c>): the
/// notification's version lets only the first record <c>Sending</c>. The other gets a
/// <see cref="ConcurrencyConflictException"/> <b>before</b> it sends and rethrows it; the consumer's retry loads the
/// notification again and finds it <c>Sent</c>.</item>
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
        var key = DeduplicationKey.Create(request.Template, request.Reference);

        var notification = await notifications.FindAsync(key, cancellationToken).ConfigureAwait(false);
        var isNew = notification is null;
        notification ??= CustomerNotification.Create(
            key, request.SourceEventId, request.SourceEventName, request.CustomerId, timeProvider.GetUtcNow());

        switch (notification.TryBeginAttempt(timeProvider.GetUtcNow()))
        {
            case AttemptStart.NotNeeded:
                LogAlreadySent(logger, request.Template, request.SourceEventId, notification.Id);
                return SendNotificationOutcome.AlreadySent;
            case AttemptStart.Resending:
                LogResendingUncertain(logger, request.Template, request.SourceEventId, notification.Id, notification.Attempts);
                break;
        }

        try
        {
            if (isNew)
            {
                await notifications.AddAsync(notification, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await notifications.UpdateAsync(notification, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ConcurrencyConflictException)
        {
            // Nothing was sent: the consumer retries the event and finds what the other worker recorded.
            LogLostRace(logger, request.Template, request.SourceEventId);
            throw;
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
        await RecordSentAsync(notification, key, CancellationToken.None).ConfigureAwait(false);
        LogSent(logger, request.Template, request.SourceEventId, notification.Id, notification.Attempts);
        return SendNotificationOutcome.Sent;
    }

    /// <summary>
    /// Saves <c>Sent</c>. If another worker changed the row while this email was on its way (it began a resend of an
    /// attempt it found unfinished), the version check refuses the save; the email is out all the same, so the row is
    /// read again and confirmed sent (<see cref="CustomerNotification.ConfirmSent"/>), or the retry would send it again.
    /// </summary>
    private async Task RecordSentAsync(CustomerNotification notification, DeduplicationKey key, CancellationToken cancellationToken)
    {
        const int maxConfirmations = 3;
        for (var confirmation = 0; ; confirmation++)
        {
            try
            {
                await notifications.UpdateAsync(notification, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ConcurrencyConflictException) when (confirmation < maxConfirmations)
            {
                var current = await notifications.FindAsync(key, cancellationToken).ConfigureAwait(false);
                if (current is null || !current.ConfirmSent(timeProvider.GetUtcNow()))
                {
                    return;
                }

                LogConfirmedAfterRace(logger, current.Id);
                notification = current;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent {Template} for event {EventId} (notification {NotificationId}, attempt {Attempts})")]
    private static partial void LogSent(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped {Template} for event {EventId}: notification {NotificationId} was already sent")]
    private static partial void LogAlreadySent(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resending {Template} for event {EventId}: the previous attempt of notification {NotificationId} never finished, its outcome is unknown (attempt {Attempts}, same Message-ID)")]
    private static partial void LogResendingUncertain(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending {Template} for event {EventId} failed (notification {NotificationId}, attempt {Attempts})")]
    private static partial void LogSendFailed(ILogger logger, NotificationTemplate template, Guid eventId, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} changed while its email was on its way; recorded it as sent")]
    private static partial void LogConfirmedAfterRace(ILogger logger, Guid notificationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Not sending {Template} for event {EventId}: another worker started the same notification first; the consumer retries")]
    private static partial void LogLostRace(ILogger logger, NotificationTemplate template, Guid eventId);
}
