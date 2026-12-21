using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;

namespace Notification.Infrastructure.Persistence.Repositories;

/// <summary>
/// The notifications log on its own <see cref="NotificationDbContext"/> (and so its own connection), not the scoped
/// one the inbox runs its transaction on: every call commits at once. See <see cref="INotificationRepository"/>.
/// </summary>
/// <remarks>
/// <para>A short transaction per call, through PgBouncer in transaction mode like everything else; no session state.</para>
/// <para>A lost race (the row's <c>Version</c> moved on, or another worker inserted the same key) is a
/// <see cref="ConcurrencyConflictException"/>. The context then forgets what it tracked, so a retry in the same scope
/// reads the row fresh instead of the stale copy.</para>
/// </remarks>
public sealed class NotificationRepository(DbContextOptions<NotificationDbContext> options) : INotificationRepository, IAsyncDisposable, IDisposable
{
    private const string PostgresUniqueViolation = "23505";

    private readonly NotificationDbContext _context = new(options);

    public Task<CustomerNotification?> FindAsync(DeduplicationKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _context.Set<CustomerNotification>().SingleOrDefaultAsync(
            notification => notification.DeduplicationKey == key, cancellationToken);
    }

    public async Task AddAsync(CustomerNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        _context.Add(notification);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(CustomerNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (_context.Entry(notification).State == EntityState.Detached)
        {
            _context.Update(notification);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    public void Dispose() => _context.Dispose();

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            _context.ChangeTracker.Clear();
            throw new ConcurrencyConflictException(ConcurrencyConflictException.DefaultMessage, exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is DbException { SqlState: PostgresUniqueViolation })
        {
            _context.ChangeTracker.Clear();
            throw new ConcurrencyConflictException("Another worker stored the same notification first; nothing was saved.", exception);
        }
    }
}
