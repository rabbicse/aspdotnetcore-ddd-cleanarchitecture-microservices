namespace Notification.Domain.Notifications;

/// <summary>Where a notification is in its life: <c>Pending → Sent</c>, or <c>Pending → Failed (→ Failed …) → Sent</c>.</summary>
public enum NotificationStatus
{
    /// <summary>Recorded, not sent yet.</summary>
    Pending = 1,

    /// <summary>The mail server accepted it. Final: it is never sent again.</summary>
    Sent = 2,

    /// <summary>The last attempt failed. The consumer retries; after its last attempt the event is dead-lettered and the
    /// notification stays <c>Failed</c>.</summary>
    Failed = 3,
}
