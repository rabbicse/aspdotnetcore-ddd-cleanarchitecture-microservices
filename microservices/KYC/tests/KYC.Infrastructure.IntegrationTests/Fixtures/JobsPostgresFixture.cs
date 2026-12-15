using KYC.BackgroundJobs.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One PostgreSQL container per test class, migrated with the job store's real EF migrations.</summary>
public sealed class JobsPostgresFixture : IAsyncLifetime
{
    private const string DefaultImage = "postgres:19-alpine";

    // Used when the default image cannot be pulled (offline, or not published yet).
    private const string FallbackImage = "postgres:18-alpine";

    private PostgreSqlContainer? _container;

    public string ConnectionString => _container!.GetConnectionString();

    public async Task InitializeAsync()
    {
        // KYC_TEST_POSTGRES_IMAGE picks an image explicitly (for example one that is already pulled).
        var configured = Environment.GetEnvironmentVariable("KYC_TEST_POSTGRES_IMAGE");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            _container = await StartAsync(configured);
        }
        else
        {
            try
            {
                _container = await StartAsync(DefaultImage);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _container = await StartAsync(FallbackImage);
            }
        }

        await using var provider = BuildServices().BuildServiceProvider();
        await provider.MigrateJobsDatabaseAsync();
    }

    public Task DisposeAsync() => _container?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    /// <summary>The job infrastructure against this container; tests add their own handlers and options.</summary>
    public IServiceCollection BuildServices(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:JobsConnection"] = ConnectionString,
            })
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddBackgroundJobsInfrastructureServices(configuration);
        return services;
    }

    /// <summary>Runs SQL directly (inspect or prepare rows).</summary>
    public async Task<T?> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private static async Task<PostgreSqlContainer> StartAsync(string image)
    {
        var container = new PostgreSqlBuilder().WithImage(image).Build();
        try
        {
            await container.StartAsync();
            return container;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }
}
