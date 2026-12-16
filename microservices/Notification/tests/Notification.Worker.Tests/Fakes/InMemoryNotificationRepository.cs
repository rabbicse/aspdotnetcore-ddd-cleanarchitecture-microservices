using System.Collections.Concurrent;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Domain.Notifications;

namespace Notification.Worker.Tests.Fakes;

/// <summary>
/// Stands in for the EF notifications log. The real one commits on a connection of its own, which SQLite in memory
/// (one shared connection, inside the inbox's transaction) cannot do; the integration tests cover it on PostgreSQL.
/// </summary>
public sealed class InMemoryNotificationRepository : INotificationRepository
{
    private readonly ConcurrentDictionary<(Guid, Guid, NotificationTemplate), CustomerNotification> _rows = new();

    public IReadOnlyCollection<CustomerNotification> All => [.. _rows.Values];

    public Task<CustomerNotification?> FindAsync(
        Guid sourceEventId, Guid customerId, NotificationTemplate notificationTemplate, CancellationToken cancellationToken) =>
        Task.FromResult(_rows.GetValueOrDefault((sourceEventId, customerId, notificationTemplate)));

    public Task AddAsync(CustomerNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!_rows.TryAdd((notification.SourceEventId, notification.CustomerId, notification.Template), notification))
        {
            throw new InvalidOperationException("Duplicate notification (unique index).");
        }

        return Task.CompletedTask;
    }

    public Task UpdateAsync(CustomerNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
}
