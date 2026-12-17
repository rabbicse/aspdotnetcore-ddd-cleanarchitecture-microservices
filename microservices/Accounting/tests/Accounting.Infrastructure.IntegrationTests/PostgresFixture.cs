using Accounting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Accounting.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container for the collection. Each test gets a database of its own with Accounting's migrations
/// applied (so the migrations, and the triggers they install, are tested too): the ledger is append-only, so tables
/// cannot be emptied between tests. Connection strings carry the PgBouncer transaction-mode settings the services use.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Override with ACCOUNTING_TEST_POSTGRES_IMAGE to use an image that is already pulled.
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("ACCOUNTING_TEST_POSTGRES_IMAGE") ?? "postgres:19-alpine").Build();

    public Task InitializeAsync() => _container.StartAsync();

    /// <summary>A new, migrated database; returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"accounting_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = name,
            NoResetOnClose = true,
            MaxAutoPrepare = 0,
        }.ConnectionString;

        await using var dbContext = CreateDbContext(connectionString);
        await dbContext.Database.MigrateAsync();
        return connectionString;
    }

    public static AccountingDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AccountingDbContext>().UseNpgsql(connectionString).Options);

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresGroup : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
