using Mehedi.Mediator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Wallet.Application;
using Wallet.Application.Sharding;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sharding;
using Wallet.Infrastructure.Sharding.Resharding;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// S3: one PostgreSQL container with <c>wal_level=logical</c> and two databases, <c>wallet_01</c> holding all 64
/// virtual shards (and the catalog) and an empty <c>wallet_02</c>, Wallet wired as in the hosts and migrated (which seeds
/// the catalog's map), and <c>wallet-reshard</c> run in process on the same shard map source, so the application follows
/// each map version at once (no relay, no Kafka; the tests publish the outbox and deliver messages by hand).
/// </summary>
public sealed class ReshardingFixture : IAsyncLifetime
{
    public const string Source = "wallet_01";
    public const string Target = "wallet_02";

    private PostgreSqlContainer? _container;
    private ServiceProvider? _services;

    public IServiceProvider Services => _services!;

    public ShardMap Map => _services!.GetRequiredService<ShardMapSource>().Current;

    public async Task InitializeAsync()
    {
        _container = await PostgresFixture.StartContainerAsync("wal_level=logical", "max_replication_slots=20", "max_wal_senders=20");
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            foreach (var database in new[] { Source, Target })
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
                await create.ExecuteNonQueryAsync();
            }
        }

        // The subscription on wallet_02 connects to wallet_01 from inside the server: its own address and port.
        var replication = new NpgsqlConnectionStringBuilder(ConnectionString(Source)) { Host = "127.0.0.1", Port = 5432 }.ConnectionString;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = ConnectionString(Source),
                ["ConnectionStrings:Kafka"] = "localhost:1",
                ["Messaging:Outbox:RelayEnabled"] = "false",
                ["Messaging:Consumer:Enabled"] = "false",
                ["Wallet:Sharding:Version"] = "2",
                ["Wallet:Sharding:Shards:0:Name"] = Source,
                ["Wallet:Sharding:Shards:0:VShards"] = "0-63",
                ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "WalletConnection",
                ["Wallet:Sharding:Shards:0:ReplicationConnectionString"] = replication,
                ["Wallet:Sharding:Shards:1:Name"] = Target,
                ["Wallet:Sharding:Shards:1:VShards"] = "",
                ["Wallet:Sharding:Shards:1:ConnectionString"] = ConnectionString(Target),
                ["Wallet:Sharding:Catalog:FrozenWait"] = "00:00:02",
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        services.AddWalletConsumers(configuration);
        services.AddWalletSagaSupervision(configuration);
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

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(_container!.GetConnectionString()) { Database = database }.ConnectionString;

    /// <summary>Runs <c>wallet-reshard</c> with these arguments (what follows <c>--reshard</c>); its exit code and output.</summary>
    public async Task<(int Exit, string Output)> ReshardAsync(CancellationToken cancellationToken, params string[] args)
    {
        await using var output = new StringWriter();
        var exit = await _services!.RunReshardAsync(ReshardCommandLine.Parse(args), output, cancellationToken);
        return (exit, output.ToString());
    }

    public Task<(int Exit, string Output)> ReshardAsync(params string[] args) => ReshardAsync(CancellationToken.None, args);

    /// <summary>Sends a request through the mediator in a fresh scope (one unit of work, like one HTTP request).</summary>
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = _services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    /// <summary>A new customer whose virtual shard is one of <paramref name="virtualShards"/>.</summary>
    public static Guid CustomerIn(IReadOnlyCollection<int> virtualShards)
    {
        while (true)
        {
            var customerId = Guid.NewGuid();
            if (virtualShards.Contains(VirtualShard.Of(customerId).Value))
            {
                return customerId;
            }
        }
    }

    /// <summary>What the relay does: every outbox row of <paramref name="database"/> marked published.</summary>
    public Task<int> PublishOutboxAsync(string database) =>
        ExecuteAsync(database, "UPDATE outbox_messages SET \"PublishedOnUtc\" = now() WHERE \"PublishedOnUtc\" IS NULL");

    public async Task<int> ExecuteAsync(string database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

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
}
