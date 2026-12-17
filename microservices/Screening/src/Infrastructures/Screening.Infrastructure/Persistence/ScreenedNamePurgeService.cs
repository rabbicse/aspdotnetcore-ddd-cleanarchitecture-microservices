using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Application.UseCases.Screenings.Retention;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence;

/// <summary>
/// Erases the screened name from checks older than <see cref="NameRetentionOptions.Retention"/> (default 30 days,
/// <see cref="NameRetentionPolicy"/>) every <see cref="NameRetentionOptions.Interval"/>, in batches of
/// <see cref="NameRetentionOptions.BatchSize"/>, each batch one short UPDATE that commits on its own. A plain
/// <see cref="BackgroundService"/> (no Hangfire), hosted by Screening.API (<c>NameRetention:Enabled</c>), like
/// <see cref="IdempotencyKeyCleanupService"/>.
/// </summary>
/// <remarks>
/// Safe on several replicas: the UPDATE only touches checks that still hold a name, so a check is erased once whoever
/// gets there first. Each erased row flows through Debezium (<c>screening.cdc.screening_checks</c>) to the indexer,
/// which replaces the <c>screening-checks</c> document with the nameless row. Logs counts only, never a name or an id.
/// </remarks>
public sealed partial class ScreenedNamePurgeService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<NameRetentionOptions> options,
    ILogger<ScreenedNamePurgeService> logger) : BackgroundService
{
    /// <summary>One run: erases every name due by now, batch by batch. Returns how many.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var policy = new NameRetentionPolicy(settings.Retention);
        var batchSize = Math.Max(1, settings.BatchSize);
        var now = clock.GetUtcNow().UtcDateTime;
        var erasableBefore = policy.ErasableBefore(now);
        var total = 0;
        int erased;
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            var checks = scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>();
            erased = await checks.ForgetNamesScreenedBeforeAsync(erasableBefore, now, batchSize, cancellationToken).ConfigureAwait(false);
            total += erased;
        }
        // Until a batch comes back short: another replica may have taken some of the rows, so a short batch can leave
        // a few due names behind, which the next run (or that replica) erases.
        while (erased == batchSize && !cancellationToken.IsCancellationRequested);

        if (total > 0)
        {
            LogErased(logger, total, settings.Retention);
        }

        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Interval, clock);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Erased the screened name of {Count} checks older than {Retention}")]
    private static partial void LogErased(ILogger logger, int count, TimeSpan retention);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Erasing screened names failed; retrying at the next interval")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
