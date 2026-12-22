using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Notification.Domain.Notifications;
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

    [Fact]
    public void The_notifications_log_is_mapped_with_one_row_per_business_key()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(CustomerNotification));

        Assert.NotNull(entity);
        Assert.Equal("notifications", entity.GetTableName());
        var unique = Assert.Single(entity.GetIndexes(), index => index.IsUnique);
        Assert.Equal(
            [nameof(CustomerNotification.DeduplicationKey)],
            unique.Properties.Select(property => property.Name));
        Assert.Equal(
            CustomerNotification.MaxDeduplicationKeyLength,
            entity.FindProperty(nameof(CustomerNotification.DeduplicationKey))!.GetMaxLength());
        Assert.Null(entity.FindProperty(nameof(CustomerNotification.MessageId)));
        Assert.Equal(typeof(string), entity.FindProperty(nameof(CustomerNotification.Status))!.GetProviderClrType());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(CustomerNotification.Template))!.GetProviderClrType());
        Assert.Equal(CustomerNotification.MaxErrorLength, entity.FindProperty(nameof(CustomerNotification.LastError))!.GetMaxLength());
        Assert.Null(entity.FindProperty("DomainEvents"));
        Assert.Equal(typeof(string), entity.FindProperty(nameof(CustomerNotification.DeduplicationKey))!.GetValueConverter()!.ProviderClrType);
        Assert.True(entity.FindProperty(nameof(CustomerNotification.Version))!.IsConcurrencyToken);
    }

    [Fact]
    public void There_is_a_migration_for_the_notifications_log()
    {
        using var context = CreateContext();

        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_AddNotifications", StringComparison.Ordinal));
        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_DeduplicateNotificationsByBusinessKey", StringComparison.Ordinal));
    }
}
