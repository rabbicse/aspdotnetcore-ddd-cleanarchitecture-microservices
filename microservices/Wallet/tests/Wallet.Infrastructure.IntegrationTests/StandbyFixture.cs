using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Wallet.Application;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// A PostgreSQL 19 primary and a streaming standby made from it (<c>pg_basebackup -R</c>) on one Docker network. The
/// standby applies every commit <see cref="ApplyDelay"/> late (<c>recovery_min_apply_delay</c>), so a read right
/// after a write is reliably stale there unless it waits. The primary is migrated with Wallet's real migrations and
/// the fixture waits until the standby has them too.
/// </summary>
public sealed class StandbyFixture : IAsyncLifetime
{
    public const string Image = "postgres:19-alpine";

    public static readonly TimeSpan ApplyDelay = TimeSpan.FromSeconds(2);

    private const string Password = "postgres";

    private INetwork? _network;
    private PostgreSqlContainer? _primary;
    private IContainer? _standby;

    public string PrimaryConnectionString => _primary!.GetConnectionString();

    public string StandbyConnectionString =>
        $"Host={_standby!.Hostname};Port={_standby.GetMappedPublicPort(5432)};Database=wallet;Username=postgres;Password={Password}";

    public async Task InitializeAsync()
    {
        _network = new NetworkBuilder().WithName($"wallet-standby-{Guid.NewGuid():N}").Build();
        await _network.CreateAsync();

        _primary = new PostgreSqlBuilder(Image)
            .WithNetwork(_network)
            .WithNetworkAliases("primary")
            .WithDatabase("wallet")
            .WithUsername("postgres")
            .WithPassword(Password)
            .Build();
        await _primary.StartAsync();
        var allowed = await _primary.ExecAsync(
        [
            "sh", "-c",
            "echo 'host replication all all scram-sha-256' >> \"$PGDATA/pg_hba.conf\" && psql -U postgres -c 'SELECT pg_reload_conf()'",
        ]);
        if (allowed.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not allow replication: {allowed.Stderr}");
        }

        _standby = new ContainerBuilder(Image)
            .WithNetwork(_network)
            .WithEnvironment("PGPASSWORD", Password)
            .WithCreateParameterModifier(parameters => parameters.User = "postgres")
            .WithEntrypoint("sh", "-c")
            .WithCommand(
                "pg_basebackup -h primary -U postgres -D /tmp/standby -R -X stream && chmod 700 /tmp/standby && " +
                $"exec postgres -D /tmp/standby -c recovery_min_apply_delay={(int)ApplyDelay.TotalMilliseconds}ms")
            .WithPortBinding(5432, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("ready to accept read-only connections"))
            .Build();
        await _standby.StartAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = PrimaryConnectionString,
                ["ConnectionStrings:Kafka"] = "localhost:1",
            })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        await using (var provider = services.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.MigrateAsync();
        }

        await WaitForStandbyAsync(TimeSpan.FromSeconds(60));
    }

    public async Task DisposeAsync()
    {
        if (_standby is not null)
        {
            await _standby.DisposeAsync();
        }

        if (_primary is not null)
        {
            await _primary.DisposeAsync();
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
        }
    }

    /// <summary>Waits until the standby has replayed everything the primary has committed so far.</summary>
    public async Task WaitForStandbyAsync(TimeSpan timeout)
    {
        var lsn = await ScalarAsync<string>(PrimaryConnectionString, "SELECT pg_current_wal_insert_lsn()::text");
        var status = await ScalarAsync<string>(StandbyConnectionString,
            $"WAIT FOR LSN '{lsn}' WITH (TIMEOUT '{(int)timeout.TotalMilliseconds}ms', NO_THROW)");
        if (status != "success")
        {
            throw new InvalidOperationException($"The standby did not catch up with {lsn}: {status}.");
        }
    }

    /// <summary>Runs SQL on the primary or the standby (inspect rows).</summary>
    public static async Task<T?> ScalarAsync<T>(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }
}
