namespace Notification.Domain.Notifications;

/// <summary>What <see cref="CustomerNotification.TryBeginAttempt"/> decided.</summary>
public enum AttemptStart
{
    /// <summary>It was already <see cref="NotificationStatus.Sent"/>: nothing changed, nothing is to be sent.</summary>
    NotNeeded = 1,

    /// <summary>A new attempt (the notification was pending or the last attempt failed): record it, then send.</summary>
    Started = 2,

    /// <summary>
    /// A new attempt after one that never finished (it was still <see cref="NotificationStatus.Sending"/>): its outcome is
    /// unknown and the mail server may already have the message. Sent again (at least once), same <c>Message-ID</c>.
    /// </summary>
    Resending = 3,
}
