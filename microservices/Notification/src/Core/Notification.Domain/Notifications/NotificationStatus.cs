namespace Notification.Domain.Notifications;

/// <summary>
/// Where a notification is in its life: <c>Pending → Sending → Sent</c>, or <c>Sending → Failed → Sending … → Sent</c>.
/// A crash during the SMTP call leaves it <c>Sending</c>; the retry sends it again (at least once).
/// </summary>
public enum NotificationStatus
{
    /// <summary>Recorded, not sent yet.</summary>
    Pending = 1,

    /// <summary>The mail server accepted it. Final: it is never sent again.</summary>
    Sent = 2,

    /// <summary>The last attempt failed. The consumer retries; after its last attempt the event is dead-lettered and the
    /// notification stays <c>Failed</c>.</summary>
    Failed = 3,

    /// <summary>
    /// An attempt started: recorded before the SMTP call. Still <c>Sending</c> afterwards means the process died
    /// mid-attempt and the outcome is unknown.
    /// </summary>
    Sending = 4,
}
