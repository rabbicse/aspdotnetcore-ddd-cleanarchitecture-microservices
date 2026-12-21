using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Notification.Infrastructure.Persistence;

public static class DatabaseMigrationExtensions
{
    /// <summary>The setting that applies the migrations at startup (local runs; compose turns it off).</summary>
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

    /// <summary>
    /// The command-line switch of the migrate-only run: apply the migrations and exit 0. Compose runs it once, in the
    /// one-shot <c>notification-migrate</c>, before any replica starts, so replicas never migrate.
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

    /// <summary>Applies Notification's pending migrations when <c>Database:MigrateOnStartup</c> is true; otherwise does nothing.</summary>
    public static async Task MigrateNotificationDatabaseIfEnabledAsync(
        this IServiceProvider services, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!configuration.GetValue<bool>(MigrateOnStartupKey))
        {
            return;
        }

        await services.MigrateNotificationDatabaseAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies Notification's pending migrations (the migrate-only run, <see cref="MigrateOnlySwitch"/>).</summary>
    public static async Task MigrateNotificationDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Database
            .MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
