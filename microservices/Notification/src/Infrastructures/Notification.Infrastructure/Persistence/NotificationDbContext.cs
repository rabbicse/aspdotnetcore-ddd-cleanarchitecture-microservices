using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Notification.Domain.Notifications;

namespace Notification.Infrastructure.Persistence;

/// <summary>
/// Notification's database on PostgreSQL (database <c>notification</c>). Holds the notifications log
/// (<c>notifications</c>, one row per message) and the idempotent inbox (events Notification.Worker has handled) from
/// Mehedi.EventBus.Outbox. Notification publishes nothing, so it has no outbox.
/// </summary>
/// <remarks>
/// Every model change needs a migration (<c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/Notification.Infrastructure
/// --startup-project src/Presentation/Notification.Worker --output-dir Persistence/Migrations</c>).
/// </remarks>
public class NotificationDbContext : DbContext
{
    public NotificationDbContext(DbContextOptions<NotificationDbContext> options) : base(options) { }

    /// <summary>For derived contexts (tests).</summary>
    protected NotificationDbContext(DbContextOptions options) : base(options) { }

    public DbSet<CustomerNotification> Notifications => Set<CustomerNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        // notifications: the notifications log, written by NotificationRepository on a context of its own so each
        // record commits at once (a sent email cannot be rolled back with the inbox's transaction).
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NotificationDbContext).Assembly);

        // inbox_messages: the ids of the events Notification.Worker has handled, written in the handler's transaction.
        modelBuilder.AddInboxMessages();
    }
}
