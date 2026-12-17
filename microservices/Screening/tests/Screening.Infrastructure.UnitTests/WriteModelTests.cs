using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

public class WriteModelTests
{
    // Builds the EF model only; no connection is opened, so no database is needed.
    private static ScreeningDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ScreeningDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);

    [Fact]
    public void The_migrations_are_up_to_date_with_the_model()
    {
        using var context = CreateContext();

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The EF model differs from the latest migration snapshot. Add a migration: dotnet ef migrations add <Name> " +
            "--project src/Infrastructures/Screening.Infrastructure --startup-project src/Presentation/Screening.API " +
            "--output-dir Persistence/Migrations");
    }

    [Fact]
    public void There_is_an_initial_migration()
    {
        using var context = CreateContext();

        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void The_outbox_and_inbox_tables_are_mapped()
    {
        using var context = CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;

        Assert.Equal("outbox_messages", model.FindEntityType(typeof(OutboxMessage))?.GetTableName());
        Assert.Equal("inbox_messages", model.FindEntityType(typeof(InboxMessage))?.GetTableName());
    }

    [Fact]
    public void Screening_checks_are_unique_per_requesting_event_and_per_transfer()
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ScreeningCheck));

        Assert.NotNull(entity);
        Assert.Equal("screening_checks", entity.GetTableName());
        Assert.Contains(entity.GetIndexes(), index =>
            index.IsUnique && index.Properties.Single().Name == nameof(ScreeningCheck.SourceEventId));
        Assert.Contains(entity.GetIndexes(), index =>
            index.IsUnique && index.Properties.Single().Name == nameof(ScreeningCheck.TransferId) &&
            index.GetFilter() == "transfer_id IS NOT NULL");
        Assert.Null(entity.FindProperty("DomainEvents"));
    }

    [Fact]
    public void The_screening_checks_migration_exists()
    {
        using var context = CreateContext();

        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_AddScreeningChecks", StringComparison.Ordinal));
    }
}
