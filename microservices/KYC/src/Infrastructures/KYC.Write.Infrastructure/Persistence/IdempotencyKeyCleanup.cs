using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// Deletes idempotency keys older than <see cref="IdempotencyOptions.KeyLifetime"/> every
/// <see cref="IdempotencyOptions.CleanupInterval"/>. One <c>DELETE</c> statement per run, so several API instances
/// running it at once only repeat a cheap no-op. A key is therefore answered for at least its lifetime, and at most one
/// interval longer.
/// </summary>
public sealed partial class IdempotencyKeyCleanup(
    IServiceScopeFactory scopeFactory,
    IOptions<IdempotencyOptions> options,
    TimeProvider clock,
    ILogger<IdempotencyKeyCleanup> logger) : BackgroundService
{
    /// <summary>Deletes the keys stored before <c>now - KeyLifetime</c>; returns how many.</summary>
    public static Task<int> PurgeExpiredAsync(
        ApplicationDbContext dbContext, TimeSpan keyLifetime, DateTime utcNow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var cutoff = utcNow - keyLifetime;
        return dbContext.IdempotencyKeys.Where(record => record.CreatedOn < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.CleanupEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.CleanupInterval, clock);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var purged = await PurgeExpiredAsync(
                    dbContext, settings.KeyLifetime, clock.GetUtcNow().UtcDateTime, stoppingToken);
                if (purged > 0)
                {
                    LogPurged(logger, purged);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // The next run tries again; an outage must not stop the host.
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired idempotency key(s)")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting expired idempotency keys failed; trying again at the next interval")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
