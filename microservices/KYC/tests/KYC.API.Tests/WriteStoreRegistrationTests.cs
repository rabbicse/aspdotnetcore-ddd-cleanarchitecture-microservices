using KYC.API.Composition;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.API.Tests;

/// <summary><c>Database:Provider</c> picks the write side's database; nothing here opens a connection.</summary>
public class WriteStoreRegistrationTests
{
    private const string Postgres = "Host=localhost;Port=1;Database=unused;Username=unused;Password=unused";
    private const string SqlServer = "Server=localhost,1;Database=unused;User Id=unused;Password=unused;";

    private static IConfiguration Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

    private static string ProviderNameFor(IConfiguration config)
    {
        using var provider = new ServiceCollection().AddWriteInfrastructureServices(config).BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ProviderName!;
    }

    [Fact]
    public void Postgres_is_the_default()
    {
        var config = Config(("ConnectionStrings:PostgresConnection", Postgres));

        Assert.Equal(WriteDatabaseProvider.Postgres, WriteStoreRegistration.GetWriteDatabaseProvider(config));
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", ProviderNameFor(config));
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    public void SqlServer_can_be_selected(string value)
    {
        var config = Config(("Database:Provider", value), ("ConnectionStrings:SqlConnection", SqlServer));

        Assert.Equal("Microsoft.EntityFrameworkCore.SqlServer", ProviderNameFor(config));
    }

    [Fact]
    public void Each_provider_uses_its_own_migrations_assembly()
    {
        using var postgres = new ServiceCollection()
            .AddWriteInfrastructureServices(Config(("ConnectionStrings:PostgresConnection", Postgres)))
            .BuildServiceProvider();
        using var sqlServer = new ServiceCollection()
            .AddWriteInfrastructureServices(Config(("Database:Provider", "SqlServer"), ("ConnectionStrings:SqlConnection", SqlServer)))
            .BuildServiceProvider();

        using var postgresScope = postgres.CreateScope();
        using var sqlServerScope = sqlServer.CreateScope();

        Assert.NotEmpty(postgresScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.GetMigrations());
        Assert.NotEmpty(sqlServerScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.GetMigrations());
    }

    [Fact]
    public void The_selected_provider_needs_its_connection_string()
    {
        var postgres = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddWriteInfrastructureServices(Config(("ConnectionStrings:SqlConnection", SqlServer))));
        var sqlServer = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddWriteInfrastructureServices(
                Config(("Database:Provider", "SqlServer"), ("ConnectionStrings:PostgresConnection", Postgres))));

        Assert.Contains("PostgresConnection", postgres.Message);
        Assert.Contains("SqlConnection", sqlServer.Message);
    }

    [Theory]
    [InlineData("Oracle")]
    [InlineData("42")]
    public void An_unknown_provider_is_rejected(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddWriteInfrastructureServices(Config(("Database:Provider", value))));

        Assert.Contains("Database:Provider", error.Message);
    }
}
