using Mehedi.Mediator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Wallet.Application;
using Wallet.Application.Sharding;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// Two physical shards in one PostgreSQL container: databases <c>wallet_01</c> (virtual shards 0–31, and the rows from
/// before sharding) and <c>wallet_02</c> (32–63), both migrated by the migrate-only path, and Wallet wired as in the
/// hosts on that map (no relay running, no Kafka). A third database, <c>wallet_backfill</c>, is left empty for the
/// migration test.
/// </summary>
public sealed class ShardedPostgresFixture : IAsyncLifetime
{
    public const string ShardOne = "wallet_01";
    public const string ShardTwo = "wallet_02";
    public const string BackfillDatabase = "wallet_backfill";

    private PostgreSqlContainer? _container;
    private ServiceProvider? _services;

    public IServiceProvider Services => _services!;

    public ShardMap Map => _services!.GetRequiredService<ShardMapSource>().Current;

    public async Task InitializeAsync()
    {
        _container = await PostgresFixture.StartContainerAsync();
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            foreach (var database in new[] { ShardOne, ShardTwo, BackfillDatabase })
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
                await create.ExecuteNonQueryAsync();
            }
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = ConnectionString(ShardOne),
                ["ConnectionStrings:Kafka"] = "localhost:1",
                ["Messaging:Outbox:RelayEnabled"] = "false",
                ["Messaging:Consumer:Enabled"] = "false",
                ["Wallet:Sharding:Version"] = "2",
                ["Wallet:Sharding:Shards:0:Name"] = ShardOne,
                ["Wallet:Sharding:Shards:0:VShards"] = "0-31",
                ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "WalletConnection",
                ["Wallet:Sharding:Shards:1:Name"] = ShardTwo,
                ["Wallet:Sharding:Shards:1:VShards"] = "32-63",
                ["Wallet:Sharding:Shards:1:ConnectionString"] = ConnectionString(ShardTwo),
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        services.AddWalletConsumers(configuration);
        services.AddWalletSagaSupervision(configuration); // the sweeps and monitors, driven by hand (nothing is started)
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await _services.MigrateWalletDatabaseAsync();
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

    /// <summary>The connection string of one database of the container.</summary>
    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(_container!.GetConnectionString()) { Database = database }.ConnectionString;

    public AsyncServiceScope CreateScope() => _services!.CreateAsyncScope();

    /// <summary>Sends a request through the mediator in a fresh scope (one unit of work, like one HTTP request).</summary>
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    /// <summary>A new customer whose virtual shard is on <paramref name="shard"/>.</summary>
    public Guid CustomerOn(string shard)
    {
        while (true)
        {
            var customerId = Guid.NewGuid();
            if (Map.OfCustomer(customerId).Name == shard)
            {
                return customerId;
            }
        }
    }

    /// <summary>Runs SQL on one database (inspect rows).</summary>
    public async Task<T?> ScalarAsync<T>(string database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    /// <summary>The virtual shard the application computes, as the column stores it.</summary>
    public static short VShardOf(Guid customerId) => (short)VirtualShard.Of(customerId).Value;
}
