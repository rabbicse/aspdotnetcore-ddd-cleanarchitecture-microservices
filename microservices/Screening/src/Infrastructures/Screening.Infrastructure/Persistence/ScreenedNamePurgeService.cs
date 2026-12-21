using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mehedi.Core.SharedKernel;
using Screening.Application.UseCases.Screenings.Retention;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Infrastructure.Persistence;

/// <summary>
/// Erases the screened name from checks older than <see cref="NameRetentionOptions.Retention"/> (default 30 days,
/// <see cref="NameRetentionPolicy"/>) every <see cref="NameRetentionOptions.Interval"/>, in batches of
/// <see cref="NameRetentionOptions.BatchSize"/>: each batch is loaded (oldest first, through the partial index), erased
/// by the aggregate (<see cref="ScreeningCheck.ForgetNameIfDue"/>, so the policy and <see cref="ScreeningCheck.ForgetName"/>
/// are the one source of truth) and saved by its own unit of work, one short transaction. A plain
/// <see cref="BackgroundService"/> (no Hangfire), hosted by Screening.API (<c>NameRetention:Enabled</c>), like
/// <see cref="IdempotencyKeyCleanupService"/>.
/// </summary>
/// <remarks>
/// Safe on several replicas: <c>screened_name</c> is the check's concurrency token, so when two replicas load the same
/// rows the second one's UPDATE matches nothing (PostgreSQL re-checks the token on the committed row), its batch is
/// rolled back with <see cref="ConcurrencyConflictException"/>, and it loads the next candidates instead: each name is
/// erased once, with the first erasure's time, and Debezium sees one change per check. Each erased row flows through
/// Debezium (<c>screening.cdc.screening_checks</c>) to the indexer, which replaces the <c>screening-checks</c> document
/// with the nameless row. Logs counts only, never a name or an id.
/// </remarks>
public sealed partial class ScreenedNamePurgeService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<NameRetentionOptions> options,
    ILogger<ScreenedNamePurgeService> logger) : BackgroundService
{
    /// <summary>
    /// Batches lost to another replica in a row before this run steps aside until the next interval. Each loss means the
    /// other replica committed a batch, so the backlog still shrinks; a saved batch resets the count.
    /// </summary>
    private const int MaxConflictsInARow = 10;

    /// <summary>One run: erases every name due by now, batch by batch. Returns how many.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var policy = new NameRetentionPolicy(settings.Retention);
        var batchSize = Math.Max(1, settings.BatchSize);
        var now = clock.GetUtcNow().UtcDateTime;
        var erasableBefore = policy.ErasableBefore(now);
        var total = 0;
        var conflictsInARow = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            await using var scope = scopes.CreateAsyncScope();
            var checks = scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var candidates = await checks.ListHoldingNameScreenedBeforeAsync(erasableBefore, batchSize, cancellationToken).ConfigureAwait(false);
            var erased = 0;
            foreach (var check in candidates)
            {
                if (check.ForgetNameIfDue(policy, now))
                {
                    erased++;
                }
            }

            if (erased == 0)
            {
                break;
            }

            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException)
            {
                // Another replica (or a customer deletion) erased some of these names first; nothing of this batch was
                // saved. Load again: the names already gone are no longer candidates.
                if (++conflictsInARow > MaxConflictsInARow)
                {
                    LogSteppedAside(logger, conflictsInARow);
                    break;
                }

                continue;
            }

            conflictsInARow = 0;
            total += erased;

            // A short batch was the last one. A candidate the policy kept (never expected) also ends the run, so it
            // cannot be loaded over and over.
            if (candidates.Count < batchSize || erased < candidates.Count)
            {
                break;
            }
        }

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Another replica won {Conflicts} batches in a row; it finishes the purge, this run stops")]
    private static partial void LogSteppedAside(ILogger logger, int conflicts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Erasing screened names failed; retrying at the next interval")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
