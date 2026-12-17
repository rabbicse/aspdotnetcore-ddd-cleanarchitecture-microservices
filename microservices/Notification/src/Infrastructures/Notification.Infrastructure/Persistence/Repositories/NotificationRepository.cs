using Microsoft.EntityFrameworkCore;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Domain.Notifications;

namespace Notification.Infrastructure.Persistence.Repositories;

/// <summary>
/// The notifications log on its own <see cref="NotificationDbContext"/> (and so its own connection), not the scoped
/// one the inbox runs its transaction on: every call commits at once. See <see cref="INotificationRepository"/>.
/// </summary>
/// <remarks>
/// A short transaction per call, through PgBouncer in transaction mode like everything else; no session state.
/// </remarks>
public sealed class NotificationRepository(DbContextOptions<NotificationDbContext> options) : INotificationRepository, IAsyncDisposable, IDisposable
{
    private readonly NotificationDbContext _context = new(options);

    public Task<CustomerNotification?> FindAsync(
        Guid sourceEventId, Guid customerId, NotificationTemplate notificationTemplate, CancellationToken cancellationToken) =>
        _context.Set<CustomerNotification>().SingleOrDefaultAsync(
            notification => notification.SourceEventId == sourceEventId
                && notification.CustomerId == customerId
                && notification.Template == notificationTemplate,
            cancellationToken);

    public async Task AddAsync(CustomerNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        _context.Add(notification);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(CustomerNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (_context.Entry(notification).State == EntityState.Detached)
        {
            _context.Update(notification);
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    public void Dispose() => _context.Dispose();
}
