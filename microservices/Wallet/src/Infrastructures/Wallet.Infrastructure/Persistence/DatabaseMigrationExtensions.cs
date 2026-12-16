using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Wallet.Infrastructure.Persistence;

public static class DatabaseMigrationExtensions
{
    /// <summary>The setting that applies the migrations at startup (on only in Docker, as in KYC).</summary>
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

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

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database
            .MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
