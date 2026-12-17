using KYC.Write.Infrastructure.Persistence;
using KYC.Write.MsSql.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.MsSql;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One SQL Server container per test class, migrated with the real EF migrations.</summary>
public sealed class SqlServerFixture : IAsyncLifetime, IWriteStoreFixture
{
    private readonly MsSqlContainer _container = new MsSqlBuilder(Environment.GetEnvironmentVariable("KYC_TEST_MSSQL_IMAGE") ?? "mcr.microsoft.com/mssql/server:2022-latest")
        // Override with KYC_TEST_MSSQL_IMAGE to use an image that is already pulled (offline or slow networks).
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Database:Provider"] = "SqlServer",
        ["ConnectionStrings:SqlConnection"] = ConnectionString,
    };

    public IServiceCollection AddWriteInfrastructure(IServiceCollection services, IConfiguration configuration) =>
        services.AddSqlServerWriteInfrastructureServices(configuration);

    public ApplicationDbContext CreateContext(string database)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        options.UseKycSqlServer(
            new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = database }.ConnectionString);
        return new ApplicationDbContext(options.Options);
    }

    public ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        options.UseKycSqlServer(ConnectionString);
        return new ApplicationDbContext(options.Options);
    }
}
