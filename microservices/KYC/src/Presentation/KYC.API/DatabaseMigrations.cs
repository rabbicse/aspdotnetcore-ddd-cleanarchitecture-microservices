using KYC.BackgroundJobs.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.API;

/// <summary>
/// The API applies KYC's two sets of migrations: the write database (the provider's own migrations assembly) and the
/// job store (schema <c>jobs</c>, PostgreSQL). Either in a migrate-only run (<see cref="MigrateOnlySwitch"/>: compose's
/// one-shot <c>kyc-migrate</c>, before any replica starts) or on start when <c>Database:MigrateOnStartup</c> is true
/// (local runs with a single instance).
/// </summary>
public static class DatabaseMigrations
{
    /// <summary>The setting that applies the migrations at startup.</summary>
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

    /// <summary>The command-line switch of the migrate-only run: apply the migrations and exit 0.</summary>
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

    /// <summary>Applies the write database's and the job store's pending migrations.</summary>
    public static async Task MigrateKycDatabasesAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database
            .MigrateAsync(cancellationToken).ConfigureAwait(false);
        await scope.ServiceProvider.MigrateJobsDatabaseAsync(cancellationToken).ConfigureAwait(false);
    }
}
