using System.Text.Json;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>
/// Runs one claimed job: resolves its handler in a fresh scope, keeps the lease alive while it runs, and records the
/// outcome (success, retry with backoff, or permanent failure).
/// </summary>
internal sealed partial class JobExecutor(
    IServiceScopeFactory scopeFactory,
    IJobStore store,
    JobTypeRegistry registry,
    IOptions<BackgroundJobOptions> options,
    ILogger<JobExecutor> logger)
{
    /// <summary>How long recording an outcome may take once the job itself is done (also during shutdown).</summary>
    private static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(15);

    private readonly BackgroundJobOptions _options = options.Value;

    /// <param name="job">The claimed row; <see cref="JobRecord.Attempts"/> already counts this attempt.</param>
    /// <param name="workerId">The lease holder.</param>
    /// <param name="abortToken">Fires when the host gives up waiting at shutdown; the job is then handed back unfinished.</param>
    public async Task RunAsync(JobRecord job, string workerId, CancellationToken abortToken)
    {
        using var activity = JobsTelemetry.StartRun(job);
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(abortToken);
        var leaseRenewal = RenewLeaseAsync(job, workerId, renewal.Token);

        JobResult result;
        try
        {
            result = await InvokeAsync(job, abortToken);
        }
        catch (OperationCanceledException) when (abortToken.IsCancellationRequested)
        {
            await renewal.CancelAsync();
            await leaseRenewal;
            using var timeout = new CancellationTokenSource(RecordTimeout);
            await TryAsync(() => store.ReleaseAsync(job.Id, workerId, job.Attempts, timeout.Token), job);
            LogReleased(logger, job.Id, job.Kind);
            return;
        }
        catch (Exception exception)
        {
            LogHandlerFailed(logger, exception, job.Id, job.Kind, job.Attempts);
            result = JobRetryPolicy.Classify(exception);
        }

        await renewal.CancelAsync();
        await leaseRenewal;

        activity?.SetTag("job.outcome", result.Outcome.ToString());
        await RecordAsync(job, workerId, result);
    }

    private async Task<JobResult> InvokeAsync(JobRecord job, CancellationToken cancellationToken)
    {
        if (!registry.TryGetByKind(job.Kind, out var descriptor))
        {
            // Queued by a newer version, or a kind that was removed: no handler here will ever run it.
            return JobResult.Permanent($"No handler is registered for job kind '{job.Kind}'.");
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var context = new JobContext(new JobId(job.Id), job.Attempts, job.MaxAttempts);
        return await descriptor.InvokeAsync(
            scope.ServiceProvider, job.Payload, JobTypeRegistry.SerializerOptions, context, cancellationToken);
    }

    private async Task RecordAsync(JobRecord job, string workerId, JobResult result)
    {
        using var timeout = new CancellationTokenSource(RecordTimeout);

        switch (result.Outcome)
        {
            case JobOutcome.Succeeded:
            {
                var resultJson = result.Value is null
                    ? null
                    : JsonSerializer.Serialize(result.Value, result.Value.GetType(), JobTypeRegistry.SerializerOptions);
                var completed = await TryAsync(() => store.CompleteAsync(job.Id, workerId, job.Attempts, resultJson, timeout.Token), job);
                if (completed)
                {
                    LogSucceeded(logger, job.Id, job.Kind, job.Attempts);
                }
                else
                {
                    LogLeaseLost(logger, job.Id, job.Kind);
                }

                break;
            }

            case JobOutcome.PermanentFailure:
            {
                var status = await TryAsync(
                    () => store.FailAsync(job.Id, workerId, job.Attempts, JobRetryPolicy.Truncate(result.Error), null, timeout.Token), job);
                LogFailedPermanently(logger, job.Id, job.Kind, job.Attempts, status ?? "lease lost");
                break;
            }

            default:
            {
                var delay = JobRetryPolicy.Backoff(job.Attempts, _options.InitialBackoff, _options.MaxBackoff, Random.Shared.NextDouble());
                var status = await TryAsync(
                    () => store.FailAsync(job.Id, workerId, job.Attempts, JobRetryPolicy.Truncate(result.Error), delay, timeout.Token), job);
                if (status == nameof(JobStatus.Queued))
                {
                    LogRetryScheduled(logger, job.Id, job.Kind, job.Attempts, job.MaxAttempts, delay);
                }
                else
                {
                    LogFailedPermanently(logger, job.Id, job.Kind, job.Attempts, status ?? "lease lost");
                }

                break;
            }
        }
    }

    /// <summary>Renews the lease every third of its duration until the job finishes.</summary>
    private async Task RenewLeaseAsync(JobRecord job, string workerId, CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.LeaseDuration / 3);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (!await store.RenewLeaseAsync(job.Id, workerId, job.Attempts, _options.LeaseDuration, cancellationToken))
                {
                    LogLeaseLost(logger, job.Id, job.Kind);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // A missed renewal is not fatal: the next one, or lease recovery, settles it.
            LogRenewFailed(logger, exception, job.Id);
        }
    }

    /// <summary>A store error while recording leaves the job Running; lease recovery retries it later.</summary>
    private async Task<T?> TryAsync<T>(Func<Task<T>> action, JobRecord job)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            LogRecordFailed(logger, exception, job.Id, job.Kind);
            return default;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} ({Kind}) succeeded on attempt {Attempt}")]
    private static partial void LogSucceeded(ILogger logger, Guid jobId, string kind, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} ({Kind}) attempt {Attempt}/{MaxAttempts} failed; retrying in {Delay}")]
    private static partial void LogRetryScheduled(ILogger logger, Guid jobId, string kind, int attempt, int maxAttempts, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} ({Kind}) failed on attempt {Attempt} and will not be retried (status: {Status})")]
    private static partial void LogFailedPermanently(ILogger logger, Guid jobId, string kind, int attempt, string status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} ({Kind}) threw on attempt {Attempt}")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, Guid jobId, string kind, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} ({Kind}) is no longer leased to this worker; its outcome was not recorded")]
    private static partial void LogLeaseLost(ILogger logger, Guid jobId, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} ({Kind}) was handed back unfinished because the worker is stopping")]
    private static partial void LogReleased(ILogger logger, Guid jobId, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Renewing the lease of job {JobId} failed")]
    private static partial void LogRenewFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording the outcome of job {JobId} ({Kind}) failed; lease recovery will retry it")]
    private static partial void LogRecordFailed(ILogger logger, Exception exception, Guid jobId, string kind);
}
