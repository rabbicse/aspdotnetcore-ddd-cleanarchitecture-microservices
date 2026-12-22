using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;

using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// Deletes expired idempotency keys (<see cref="IdempotencyOptions.KeyLifetime"/>, default 24 hours) every
/// <see cref="IdempotencyCleanupOptions.Interval"/>, in batches of <see cref="IdempotencyCleanupOptions.BatchSize"/>.
/// A plain <see cref="BackgroundService"/> (no Hangfire), hosted by Wallet.API (<c>Idempotency:Cleanup:Enabled</c>).
/// Deleting is idempotent, so several replicas may run it at once. An expired key answers nothing even before it is
/// deleted, so the job only keeps the table small.
/// </summary>
public sealed partial class IdempotencyKeyCleanupService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<IdempotencyOptions> options,
    ILogger<IdempotencyKeyCleanupService> logger) : BackgroundService
{
    /// <summary>One run: deletes every key expired by now, shard by shard, batch by batch. Returns how many.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var batchSize = Math.Max(1, options.Value.Cleanup.BatchSize);
        var now = clock.GetUtcNow().UtcDateTime;
        var total = 0;
        foreach (var shard in scopes.Shards())
        {
            int deleted;
            do
            {
                await using var scope = scopes.CreateShardScope(shard);
                var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
                deleted = await store.DeleteExpiredAsync(now, batchSize, cancellationToken).ConfigureAwait(false);
                total += deleted;
            }
            while (deleted == batchSize && !cancellationToken.IsCancellationRequested);
        }

        if (total > 0)
        {
            LogDeleted(logger, total);
        }

        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Cleanup.Interval, clock);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed run (database away) must not stop the host; the next tick tries again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired idempotency keys")]
    private static partial void LogDeleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting expired idempotency keys failed; retrying at the next interval")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
