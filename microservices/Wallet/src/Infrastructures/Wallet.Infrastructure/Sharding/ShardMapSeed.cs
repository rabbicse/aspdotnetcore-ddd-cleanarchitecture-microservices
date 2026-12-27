using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wallet.Application.Sharding;
using Wallet.Infrastructure.Sharding.Resharding;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// Seeds the catalog with its first map (the migrate-only run, after every shard is migrated). The configured map,
/// except where the data says otherwise: a virtual shard whose rows are all on another physical shard than the
/// configuration's stays where its rows are (with a warning) until <c>wallet-reshard</c> moves it. That is what makes it
/// safe to turn the overlay <c>shard</c> on over a <c>wallet</c> database that already holds customers of virtual shards
/// 32-63: they keep being found on <c>wallet</c>, and a move takes them to <c>wallet_02</c>. An existing catalog is never
/// changed here (only <c>wallet-reshard</c> changes it); a configuration that differs from it is reported.
/// </summary>
public static partial class ShardMapSeed
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<ShardCatalog>() is not { } catalog)
        {
            return;
        }

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ShardMapSeed));
        var maps = services.GetRequiredService<ShardMapSource>();
        var configured = maps.Configured;
        if (await catalog.ReadLatestAsync(cancellationToken).ConfigureAwait(false) is { } latest)
        {
            var (map, _) = maps.Apply(latest.Version, latest.Document);
            var differs = configured.Shards.Where(shard => configured.RangesOf(shard) != map.RangesOf(shard)).Select(shard => shard.Name).ToList();
            if (differs.Count > 0)
            {
                LogCatalogWins(logger, map.Version, string.Join(", ", differs));
            }

            return;
        }

        var tables = ReshardTables.From(services.GetRequiredService<IServiceScopeFactory>());
        var holders = new Dictionary<int, List<PhysicalShard>>();
        foreach (var shard in configured.Shards)
        {
            foreach (var virtualShard in await VirtualShardsWithRowsAsync(shard, tables, cancellationToken).ConfigureAwait(false))
            {
                (holders.TryGetValue(virtualShard, out var list) ? list : holders[virtualShard] = []).Add(shard);
            }
        }

        var document = configured.ToDocument();
        foreach (var (virtualShard, shards) in holders.OrderBy(pair => pair.Key))
        {
            if (shards.Count > 1)
            {
                throw new InvalidOperationException(
                    $"Virtual shard {virtualShard} has rows on {string.Join(" and ", shards.Select(shard => shard.Name))}: resolve that by hand before sharding.");
            }

            var configuredShard = configured[VirtualShard.Restore(virtualShard)];
            if (!ReferenceEquals(shards[0], configuredShard))
            {
                LogKeptWithData(logger, virtualShard, shards[0].Name, configuredShard.Name);
                document = document.Assign([virtualShard], shards[0].Name);
            }
        }

        var published = await catalog.PublishAsync(null, configured.Version, document, "seeded by wallet-migrate", cancellationToken)
            .ConfigureAwait(false);
        if (await catalog.ReadLatestAsync(cancellationToken).ConfigureAwait(false) is { } seeded)
        {
            var (map, _) = maps.Apply(seeded.Version, seeded.Document);
            if (logger.IsEnabled(LogLevel.Information))
            {
                LogSeeded(logger, published, map.Version, string.Join("; ", map.Shards.Select(shard => $"{shard.Name}={map.RangesOf(shard)}")));
            }
        }
    }

    private static async Task<IReadOnlyList<int>> VirtualShardsWithRowsAsync(PhysicalShard shard, ReshardTables tables, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(shard.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var union = string.Join(" UNION ", tables.Names.Select(table => $"SELECT DISTINCT vshard FROM {table} WHERE vshard IS NOT NULL"));
        await using var command = new NpgsqlCommand($"SELECT DISTINCT vshard FROM ({union}) AS rows ORDER BY 1", connection);
        var found = new List<int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(reader.GetInt16(0));
        }

        return found;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Virtual shard {VirtualShard} keeps its rows on '{Holder}' (the configuration puts it on '{Configured}'): move it with wallet-reshard")]
    private static partial void LogKeptWithData(ILogger logger, int virtualShard, string holder, string configured);

    [LoggerMessage(Level = LogLevel.Information, Message = "Shard map catalog seeded (by this run: {ByThisRun}), version {Version}: {Shards}")]
    private static partial void LogSeeded(ILogger logger, bool byThisRun, int version, string shards);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The shard map catalog (version {Version}) differs from the configuration for {Shards}: the catalog is in force; wallet-reshard changes it")]
    private static partial void LogCatalogWins(ILogger logger, int version, string shards);
}
