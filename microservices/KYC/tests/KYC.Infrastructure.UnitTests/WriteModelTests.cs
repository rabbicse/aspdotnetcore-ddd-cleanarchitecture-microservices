using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Write.Infrastructure.Persistence;
using KYC.Write.MsSql.Infrastructure;
using KYC.Write.Postgres.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KYC.Infrastructure.UnitTests;

public class WriteModelTests
{
    public const string SqlServer = "SqlServer";
    public const string Postgres = "Postgres";

    public static TheoryData<string> Providers => [Postgres, SqlServer];

    // Builds the EF model only; no connection is opened, so no database is needed.
    private static ApplicationDbContext CreateContext(string provider = Postgres)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        _ = provider switch
        {
            SqlServer => options.UseKycSqlServer("Server=unused;Database=unused;"),
            _ => options.UseKycPostgres("Host=unused;Database=unused;"),
        };

        return new ApplicationDbContext(options.Options);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void The_migrations_are_up_to_date_with_the_model(string provider)
    {
        // Fails when someone changes the entity model without adding a migration (or the other way round),
        // for either provider: each keeps its own migrations and snapshot.
        using var context = CreateContext(provider);
        var project = provider == SqlServer ? "KYC.Write.MsSql.Infrastructure" : "KYC.Write.Postgres.Infrastructure";
        var environment = provider == SqlServer ? "Database__Provider=SqlServer " : string.Empty;

        Assert.False(
            context.Database.HasPendingModelChanges(),
            $"The EF model differs from the latest {provider} migration snapshot. Add a migration: " +
            $"{environment}dotnet ef migrations add <Name> --project src/Infrastructures/{project} --startup-project src/Presentation/KYC.API");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Each_provider_finds_its_own_migrations(string provider)
    {
        using var context = CreateContext(provider);

        var migrations = context.Database.GetMigrations().ToList();

        Assert.NotEmpty(migrations);
        Assert.Contains(migrations, migration => migration.EndsWith("_TransactionalOutbox", StringComparison.Ordinal)
                                                 || migration.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void Domain_events_are_not_persisted()
    {
        using var context = CreateContext();

        var customer = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Customer));

        Assert.NotNull(customer);
        Assert.Null(customer.FindProperty(nameof(Customer.DomainEvents)));
    }

    [Fact]
    public void The_address_is_stored_inside_the_customer_table()
    {
        using var context = CreateContext();

        var customer = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Customer));

        Assert.NotNull(customer);
        Assert.Equal(nameof(Customer), customer.GetTableName());
        var address = customer.FindNavigation(nameof(Customer.Address));
        Assert.NotNull(address);
        Assert.True(address.TargetEntityType.IsOwned());
    }
}
