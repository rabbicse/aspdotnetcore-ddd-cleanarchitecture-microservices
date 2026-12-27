using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Persistence;

public static class DatabaseMigrationExtensions
{
    /// <summary>The setting that applies the migrations at startup (local runs; compose turns it off).</summary>
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

    /// <summary>
    /// The command-line switch of the migrate-only run: apply the migrations and exit 0. Compose runs it once, in the
    /// one-shot <c>wallet-migrate</c>, before any replica starts, so replicas never migrate.
    /// </summary>
    public const string MigrateOnlySwitch = "--migrate";

    /// <summary>
    /// True when <paramref name="args"/> hold <see cref="MigrateOnlySwitch"/>. <paramref name="hostArgs"/> are the
    /// arguments without it, for the host builder (whose command-line configuration must not see a bare switch).
    /// </summary>
    public static bool IsMigrateOnly(string[] args, out string[] hostArgs)
    {
        ArgumentNullException.ThrowIfNull(args);

        hostArgs = [.. args.Where(arg => !string.Equals(arg, MigrateOnlySwitch, StringComparison.OrdinalIgnoreCase))];
        return hostArgs.Length != args.Length;
    }

    /// <summary>Applies Wallet's pending migrations when <c>Database:MigrateOnStartup</c> is true; otherwise does nothing.</summary>
    public static async Task MigrateWalletDatabaseIfEnabledAsync(
        this IServiceProvider services, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!configuration.GetValue<bool>(MigrateOnStartupKey))
        {
            return;
        }

        await services.MigrateWalletDatabaseAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies Wallet's pending migrations on every physical shard of the map, one after the other (the migrate-only
    /// run, <see cref="MigrateOnlySwitch"/>). A new shard is migrated before the map routes anything to it. Then the
    /// shard map catalog gets its first map if it has none (<see cref="ShardMapSeed"/>).
    /// </summary>
    public static async Task MigrateWalletDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        foreach (var shard in scopes.Shards())
        {
            await using var scope = scopes.CreateShardScope(shard);
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database
                .MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        await ShardMapSeed.SeedAsync(services, cancellationToken).ConfigureAwait(false);
    }
}
