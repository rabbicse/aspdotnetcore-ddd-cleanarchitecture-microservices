using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Wallet.Application;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container per test class, migrated with Wallet's real EF migrations, and Wallet's application and
/// infrastructure wired as in the hosts (no outbox relay, no Kafka consumer).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private const string DefaultImage = "postgres:19-alpine";

    // Used when the default image cannot be pulled (offline, or not published yet).
    private const string FallbackImage = "postgres:18-alpine";

    private PostgreSqlContainer? _container;
    private ServiceProvider? _services;

    public string ConnectionString => _container!.GetConnectionString();

    public IServiceProvider Services => _services!;

    public async Task InitializeAsync()
    {
        _container = await StartContainerAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = ConnectionString,
                ["ConnectionStrings:Kafka"] = "localhost:1",
                ["Messaging:Outbox:RelayEnabled"] = "false",
                ["Messaging:Consumer:Enabled"] = "false",
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        services.AddWalletConsumers(configuration);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public AsyncServiceScope CreateScope() => _services!.CreateAsyncScope();

    /// <summary>Sends a request through the mediator in a fresh scope (one unit of work, like one HTTP request).</summary>
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    /// <summary>
    /// A top-up request and its card approval (what Wallet.Worker does on <c>partners.card-charge-approved.v1</c>):
    /// the wallet is credited. Returns the top-up id.
    /// </summary>
    public async Task<Guid> FundAsync(Guid walletId, long amount, string key)
    {
        var accepted = await SendAsync(new TopUpWalletCommand(walletId, amount, key));
        var topUpId = accepted.Value.Body!.TopUpId;
        await SendAsync(new CompleteTopUpCommand(topUpId, amount, "BDT", "test-card"));
        return topUpId;
    }

    /// <summary>Opens a wallet for a new verified customer and returns its id.</summary>
    public async Task<Guid> OpenWalletAsync()
    {
        var result = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        return result.Value;
    }

    /// <summary>Runs SQL directly (inspect rows).</summary>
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

    /// <summary>
    /// Starts a PostgreSQL container: <c>WALLET_TEST_POSTGRES_IMAGE</c> when set (for example an image that is already
    /// pulled), else the default image, else the fallback. <paramref name="settings"/> are server settings
    /// (<c>wal_level=logical</c>), each passed as <c>-c</c>.
    /// </summary>
    internal static async Task<PostgreSqlContainer> StartContainerAsync(params string[] settings)
    {
        var configured = Environment.GetEnvironmentVariable("WALLET_TEST_POSTGRES_IMAGE");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return await StartAsync(configured, settings);
        }

        try
        {
            return await StartAsync(DefaultImage, settings);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return await StartAsync(FallbackImage, settings);
        }
    }

    private static async Task<PostgreSqlContainer> StartAsync(string image, string[] settings)
    {
        var builder = new PostgreSqlBuilder(image);
        foreach (var setting in settings)
        {
            builder = builder.WithCommand("-c", setting);
        }

        var container = builder.Build();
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
