namespace Notification.Domain.Notifications;

/// <summary>How a notification is delivered. Email only for now; the message sandbox also accepts SMS.</summary>
public enum NotificationChannel
{
    Email = 1,
}
