using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Payout.Infrastructure.Persistence;

public static class DatabaseMigrationExtensions
{
    /// <summary>The setting that applies the migrations at startup (on only in Docker, as in KYC).</summary>
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

    /// <summary>Applies Payout's pending migrations when <c>Database:MigrateOnStartup</c> is true; otherwise does nothing.</summary>
    public static async Task MigratePayoutDatabaseIfEnabledAsync(
        this IServiceProvider services, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!configuration.GetValue<bool>(MigrateOnStartupKey))
        {
            return;
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Database
            .MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
