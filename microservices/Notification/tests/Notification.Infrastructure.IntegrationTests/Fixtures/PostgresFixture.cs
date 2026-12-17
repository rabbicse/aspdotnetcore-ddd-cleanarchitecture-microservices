using Microsoft.EntityFrameworkCore;
using Notification.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Notification.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One PostgreSQL container per test class, migrated with Notification's real EF migrations.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // NOTIFICATION_TEST_POSTGRES_IMAGE picks another image (for example one already pulled).
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("NOTIFICATION_TEST_POSTGRES_IMAGE") ?? "postgres:18-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public NotificationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<NotificationDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
