using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Notification.Infrastructure.Persistence;

/// <summary>
/// Notification's database on PostgreSQL (database <c>notification</c>). Holds the idempotent inbox (events
/// Notification.Worker has handled) from Mehedi.EventBus.Outbox. Notification publishes nothing, so it has no outbox.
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        // TODO(notification): the notifications log (one row per event and template, written by the handler in the
        //   inbox's transaction), configured with IEntityTypeConfiguration in this assembly.

        // inbox_messages: the ids of the events Notification.Worker has handled, written in the handler's transaction.
        modelBuilder.AddInboxMessages();
    }
}
