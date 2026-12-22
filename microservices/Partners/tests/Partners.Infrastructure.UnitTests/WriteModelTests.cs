using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Domain.SeedWork;
using Partners.Infrastructure.Persistence;

namespace Partners.Infrastructure.UnitTests;

public class WriteModelTests
{
    // Builds the EF model only; no connection is opened, so no database is needed.
    private static PartnersDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PartnersDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);

    [Fact]
    public void The_migrations_are_up_to_date_with_the_model()
    {
        using var context = CreateContext();

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The EF model differs from the latest migration snapshot. Add a migration: dotnet ef migrations add <Name> " +
            "--project src/Infrastructures/Partners.Infrastructure --startup-project src/Presentation/Partners.Worker " +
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

    [Theory]
    [InlineData(typeof(BankPayment))]
    [InlineData(typeof(CardCharge))]
    public void The_amount_keeps_its_columns_and_the_version_is_the_concurrency_token(Type aggregate)
    {
        using var context = CreateContext();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(aggregate);

        Assert.NotNull(entity);
        var amount = entity.FindComplexProperty("Amount");
        Assert.NotNull(amount);
        Assert.Equal("amount", amount.ComplexType.FindProperty(nameof(Money.MinorUnits))!.GetColumnName());
        Assert.Equal("currency", amount.ComplexType.FindProperty(nameof(Money.Currency))!.GetColumnName());
        Assert.Equal(Money.CurrencyLength, amount.ComplexType.FindProperty(nameof(Money.Currency))!.GetMaxLength());
        var version = entity.FindProperty("Version");
        Assert.NotNull(version);
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal("version", version.GetColumnName());
    }
}
