using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Repositories;

/// <summary>
/// The notifications log: every notification and whether it was sent.
/// </summary>
/// <remarks>
/// Each call commits on its own, outside the inbox's transaction. That is deliberate: a send cannot be rolled back,
/// so "sent" must be recorded even when the event's handling later fails and the inbox rolls back. A retry then
/// finds the notification sent and does not send it again (a transfer's sender is not told twice because the
/// recipient's email failed).
/// </remarks>
public interface INotificationRepository
{
    /// <summary>The notification with this deduplication key (template and business fact), or null.</summary>
    Task<CustomerNotification?> FindAsync(string deduplicationKey, CancellationToken cancellationToken);

    /// <summary>Stores a new notification and commits. A second one with the same key is refused (unique index).</summary>
    Task AddAsync(CustomerNotification notification, CancellationToken cancellationToken);

    /// <summary>Commits the changes to a notification returned by <see cref="FindAsync"/> or added with <see cref="AddAsync"/>.</summary>
    Task UpdateAsync(CustomerNotification notification, CancellationToken cancellationToken);
}
