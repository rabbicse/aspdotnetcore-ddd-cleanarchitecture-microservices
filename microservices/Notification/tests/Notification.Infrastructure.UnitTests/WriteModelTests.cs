using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Notification.Infrastructure.Persistence;

namespace Notification.Infrastructure.UnitTests;

public class WriteModelTests
{
    // Builds the EF model only; no connection is opened, so no database is needed.
    private static NotificationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<NotificationDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);

    [Fact]
    public void The_migrations_are_up_to_date_with_the_model()
    {
        using var context = CreateContext();

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The EF model differs from the latest migration snapshot. Add a migration: dotnet ef migrations add <Name> " +
            "--project src/Infrastructures/Notification.Infrastructure --startup-project src/Presentation/Notification.Worker " +
            "--output-dir Persistence/Migrations");
    }

    [Fact]
    public void There_is_an_initial_migration()
    {
        using var context = CreateContext();

        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void The_inbox_table_is_mapped_and_there_is_no_outbox()
    {
        using var context = CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;

        Assert.Equal("inbox_messages", model.FindEntityType(typeof(InboxMessage))?.GetTableName());
        Assert.Null(model.FindEntityType(typeof(OutboxMessage))); // Notification publishes nothing
    }
}
