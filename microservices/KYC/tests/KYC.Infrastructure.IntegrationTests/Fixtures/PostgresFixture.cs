using KYC.Write.Infrastructure.Persistence;
using KYC.Write.Postgres.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One PostgreSQL container per test class, migrated with the real EF migrations.</summary>
public sealed class PostgresFixture : IAsyncLifetime, IWriteStoreFixture
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("KYC_TEST_POSTGRES_IMAGE") ?? "postgres:19-alpine")
        // Override with KYC_TEST_POSTGRES_IMAGE to use an image that is already pulled (offline or slow networks).
        .Build();

    // The settings recommended for PgBouncer in transaction pooling mode, so the tests run with them too.
    public string ConnectionString => _container.GetConnectionString() + ";No Reset On Close=true;Max Auto Prepare=0";

    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Database:Provider"] = "Postgres",
        ["ConnectionStrings:PostgresConnection"] = ConnectionString,
    };

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public IServiceCollection AddWriteInfrastructure(IServiceCollection services, IConfiguration configuration) =>
        services.AddPostgresWriteInfrastructureServices(configuration);

    public ApplicationDbContext CreateContext(string database)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        options.UseKycPostgres(new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString) { Database = database }.ConnectionString);
        return new ApplicationDbContext(options.Options);
    }

    public ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        options.UseKycPostgres(ConnectionString);
        return new ApplicationDbContext(options.Options);
    }
}
