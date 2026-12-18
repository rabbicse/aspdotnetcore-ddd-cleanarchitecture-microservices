using Microsoft.EntityFrameworkCore;
using Npgsql;
using Partners.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Partners.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container for the collection, with Partners' migrations applied (so the migrations are tested too).
/// The connection string carries the PgBouncer transaction-mode settings the services use.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Override with PARTNERS_TEST_POSTGRES_IMAGE to use an image that is already pulled.
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("PARTNERS_TEST_POSTGRES_IMAGE") ?? "postgres:19-alpine").Build();

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            NoResetOnClose = true,
            MaxAutoPrepare = 0,
        }.ConnectionString;

        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public PartnersDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<PartnersDbContext>().UseNpgsql(ConnectionString).Options);

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresGroup : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
