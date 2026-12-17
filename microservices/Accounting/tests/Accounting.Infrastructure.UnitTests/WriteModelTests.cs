using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Accounting.Infrastructure.Persistence;

namespace Accounting.Infrastructure.UnitTests;

public class WriteModelTests
{
    // Builds the EF model only; no connection is opened, so no database is needed.
    private static AccountingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AccountingDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);

    [Fact]
    public void The_migrations_are_up_to_date_with_the_model()
    {
        using var context = CreateContext();

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The EF model differs from the latest migration snapshot. Add a migration: dotnet ef migrations add <Name> " +
            "--project src/Infrastructures/Accounting.Infrastructure --startup-project src/Presentation/Accounting.API " +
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

        Assert.Null(model.FindEntityType(typeof(OutboxMessage)));
        Assert.Equal("inbox_messages", model.FindEntityType(typeof(InboxMessage))?.GetTableName());
    }

    [Fact]
    public void The_migration_installs_the_append_only_and_balance_triggers()
    {
        using var context = CreateContext();

        var script = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().GenerateScript();

        Assert.Contains("CREATE CONSTRAINT TRIGGER journal_entries_balanced", script, StringComparison.Ordinal);
        Assert.Contains("CREATE CONSTRAINT TRIGGER journal_lines_balanced", script, StringComparison.Ordinal);
        foreach (var table in LedgerGuards.AppendOnlyTables)
        {
            Assert.Contains($"CREATE TRIGGER {table}_append_only BEFORE UPDATE OR DELETE ON {table}", script, StringComparison.Ordinal);
            Assert.Contains($"CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON {table}", script, StringComparison.Ordinal);
        }

        Assert.Contains("INSERT INTO accounts", script, StringComparison.Ordinal);
    }
}
