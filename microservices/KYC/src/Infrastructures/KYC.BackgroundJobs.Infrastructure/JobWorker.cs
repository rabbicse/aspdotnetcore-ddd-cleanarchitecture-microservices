using System.Collections.Concurrent;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>
/// Claims and runs jobs, up to <see cref="BackgroundJobOptions.Concurrency"/> at a time.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Claims take only as many jobs as there are free slots, with one atomic <c>UPDATE … FOR UPDATE SKIP LOCKED</c>.</item>
/// <item>An idle worker sleeps until <c>NOTIFY kyc_jobs</c> (sent on enqueue) wakes it, or the poll interval passes.</item>
/// <item>A maintenance loop re-queues jobs whose worker died (expired lease) and purges old finished jobs.</item>
/// <item>Shutdown: claiming stops at once; running jobs may finish until the host's shutdown timeout, after which they
/// are cancelled and handed back unfinished.</item>
/// </list>
/// </remarks>
internal sealed partial class JobWorker : BackgroundService
{
    private readonly IJobStore _store;
    private readonly JobExecutor _executor;
    private readonly JobsDatabase _database;
    private readonly BackgroundJobOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<JobWorker> _logger;

    private readonly CancellationTokenSource _abortJobs = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public JobWorker(
        IJobStore store,
        JobExecutor executor,
        JobsDatabase database,
        IOptions<BackgroundJobOptions> options,
        TimeProvider timeProvider,
        ILogger<JobWorker> logger)
    {
        _store = store;
        _executor = executor;
        _database = database;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        var workerId = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid():N}";
        WorkerId = workerId.Length <= 200 ? workerId : workerId[^200..];
    }

    /// <summary>Identifies this worker in job leases (<c>locked_by</c>).</summary>
    public string WorkerId { get; }

    /// <summary>Completes once the worker listens for notifications (tests wait on it).</summary>
    public Task Listening => _listening.Task;

    /// <summary>Jobs running right now.</summary>
    public int RunningCount => _running.Count;

    /// <summary>Wakes an idle dispatcher (notification received, job handed back, lease recovered).</summary>
    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already awake.
        }
        catch (ObjectDisposedException)
        {
            // Stopped.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            LogDisabled(_logger);
            return;
        }

        LogStarted(_logger, WorkerId, _options.Concurrency);

        var listener = ListenAsync(stoppingToken);
        var maintenance = MaintainAsync(stoppingToken);

        try
        {
            await DispatchAsync(stoppingToken);
        }
        finally
        {
            // No new claims from here on. Let what is running finish; StopAsync aborts it at the host's timeout.
            await Task.WhenAll(_running.Values);
            await Task.WhenAll(listener, maintenance);
            LogStopped(_logger, WorkerId);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // The host cancels this token when its shutdown timeout runs out: stop waiting, cancel the jobs still running.
        await using var registration = cancellationToken.Register(
            static state => ((CancellationTokenSource)state!).Cancel(), _abortJobs);

        await base.StopAsync(cancellationToken);

        if (cancellationToken.IsCancellationRequested && ExecuteTask is { IsCompleted: false } execution)
        {
            // Give cancelled jobs a moment to hand themselves back before the container disappears.
            await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
        }
    }

    public override void Dispose()
    {
        _abortJobs.Dispose();
        _wake.Dispose();
        base.Dispose();
    }

    private async Task DispatchAsync(CancellationToken stoppingToken)
    {
        using var slots = new SemaphoreSlim(_options.Concurrency, _options.Concurrency);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Wait for at least one free slot, then take every other free slot too.
                await slots.WaitAsync(stoppingToken);
                var free = 1;
                while (free < _options.Concurrency && slots.Wait(0, CancellationToken.None))
                {
                    free++;
                }

                IReadOnlyList<JobRecord> claimed = [];
                try
                {
                    // Not cancellable: a claim cancelled after it committed would strand its jobs until their lease expired.
                    claimed = await _store.ClaimAsync(WorkerId, free, _options.LeaseDuration, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    // The database may be down or still migrating: keep the worker alive and try again after the poll interval.
                    LogClaimFailed(_logger, exception);
                }
                finally
                {
                    // Give back the slots no job was claimed for; each claimed job releases its own when it ends.
                    if (free > claimed.Count)
                    {
                        slots.Release(free - claimed.Count);
                    }
                }

                foreach (var job in claimed)
                {
                    Start(job, slots);
                }

                if (claimed.Count < free)
                {
                    // Nothing more is due: sleep until a notification or the poll interval.
                    await _wake.WaitAsync(_options.PollInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // Wait for running jobs before the semaphore is disposed (they release their slot when done).
        await Task.WhenAll(_running.Values);
    }

    private void Start(JobRecord job, SemaphoreSlim slots)
    {
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running[job.Id] = RunAsync();
        registered.SetResult();

        async Task RunAsync()
        {
            await registered.Task.ConfigureAwait(false);
            try
            {
                await Task.Yield(); // leave the dispatcher loop before the handler starts
                await _executor.RunAsync(job, WorkerId, _abortJobs.Token);
            }
            catch (Exception exception)
            {
                LogUnexpected(_logger, exception, job.Id);
            }
            finally
            {
                _running.TryRemove(job.Id, out _);
                slots.Release();
            }
        }
    }

    /// <summary>Holds a <c>LISTEN kyc_jobs</c> connection and wakes the dispatcher on every notification.</summary>
    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await _database.DataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, _) => Wake();

                await using (var listen = new NpgsqlCommand($"LISTEN {PostgresJobStore.NotificationChannel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                _listening.TrySetResult();
                Wake(); // catch up on anything queued while not listening

                while (!stoppingToken.IsCancellationRequested)
                {
                    // Wake up now and then to prove the connection is alive; a dead one throws and is reopened.
                    if (!await connection.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken))
                    {
                        await using var ping = new NpgsqlCommand("SELECT 1", connection);
                        await ping.ExecuteScalarAsync(stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Polling still finds work; reconnect after a pause.
                LogListenFailed(_logger, exception, _options.ListenerReconnectDelay);
                if (!await DelayAsync(_options.ListenerReconnectDelay, stoppingToken))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Recovers expired leases, expires old idempotency keys and purges finished jobs past their retention.</summary>
    private async Task MaintainAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var recovered = await _store.RecoverExpiredLeasesAsync(stoppingToken);
                if (recovered > 0)
                {
                    LogRecovered(_logger, recovered);
                    Wake();
                }

                var expired = await _store.ExpireIdempotencyKeysAsync(_options.IdempotencyKeyLifetime, stoppingToken);
                if (expired > 0)
                {
                    LogKeysExpired(_logger, expired);
                }

                var purged = await _store.PurgeFinishedAsync(_options.RetentionPeriod, stoppingToken);
                if (purged > 0)
                {
                    LogPurged(_logger, purged);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogMaintenanceFailed(_logger, exception);
            }

            if (!await DelayAsync(_options.MaintenanceInterval, stoppingToken))
            {
                break;
            }
        }
    }

    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, _timeProvider, cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Background job workers are disabled in this process (BackgroundJobs:Enabled=false)")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job worker {WorkerId} started with {Concurrency} slots")]
    private static partial void LogStarted(ILogger logger, string workerId, int concurrency);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job worker {WorkerId} stopped")]
    private static partial void LogStopped(ILogger logger, string workerId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Claiming jobs failed; retrying after the poll interval")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error running job {JobId}")]
    private static partial void LogUnexpected(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Listening for job notifications failed; reconnecting in {Delay} (polling continues meanwhile)")]
    private static partial void LogListenFailed(ILogger logger, Exception exception, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recovered {Count} job(s) whose worker stopped responding")]
    private static partial void LogRecovered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleared the idempotency key of {Count} job(s) past its lifetime")]
    private static partial void LogKeysExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} finished job(s) past their retention period")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job maintenance failed; retrying next round")]
    private static partial void LogMaintenanceFailed(ILogger logger, Exception exception);
}
