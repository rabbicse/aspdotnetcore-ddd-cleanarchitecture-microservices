using Microsoft.EntityFrameworkCore;
using Npgsql;
using Payout.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container for the collection, with Payout's migrations applied (so the migrations are tested too).
/// The connection string carries the PgBouncer transaction-mode settings the services use.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Override with PAYOUT_TEST_POSTGRES_IMAGE to use an image that is already pulled.
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("PAYOUT_TEST_POSTGRES_IMAGE") ?? "postgres:19-alpine").Build();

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

    public PayoutDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<PayoutDbContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>Empties Payout's tables between tests.</summary>
    public async Task ResetAsync()
    {
        await using var dbContext = CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync("TRUNCATE payouts, outbox_messages, inbox_messages, fake_bank.payments");
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresGroup : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
