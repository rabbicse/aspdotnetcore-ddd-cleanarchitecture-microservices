using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// Background service that delivers outbox messages to the broker, oldest first. A failing message stops the round,
/// so later messages cannot overtake it, and is retried with exponential backoff until it is dead-lettered.
/// </summary>
/// <remarks>
/// Each publish attempt is a producer span on the <c>KYC</c> activity source, a child of the trace that staged the
/// message, and is counted and timed on the <c>KYC</c> meter (see <see cref="OutboxTelemetry"/>).
/// </remarks>
public sealed partial class OutboxRelay(
    IServiceScopeFactory scopeFactory,
    IMessagePublisher publisher,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxRelay> logger,
    OutboxTelemetry? telemetry = null) : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;
    private readonly OutboxTelemetry _telemetry = telemetry ?? new OutboxTelemetry();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await RelayOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // The database may be down or still migrating: keep the relay alive.
                LogRoundFailed(logger, exception);
            }

            if (published == 0)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>Claims one batch and publishes it. Returns how many messages were published.</summary>
    public async Task<int> RelayOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var batch = await store.ClaimBatchAsync(_options.BatchSize, _options.LeaseDuration, now, cancellationToken);

        var published = 0;
        var destination = publisher.DestinationName;
        foreach (var message in batch)
        {
            try
            {
                await PublishTracedAsync(message, destination, cancellationToken);
                await store.MarkPublishedAsync(message, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
                published++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var failedAt = timeProvider.GetUtcNow().UtcDateTime;
                var nextAttempt = failedAt + Backoff(message.Attempts + 1);
                await store.MarkFailedAsync(
                    message, exception.Message, failedAt, nextAttempt, _options.MaxAttempts, CancellationToken.None);

                LogPublishFailed(logger, exception, message.Name, message.Id, message.Attempts + 1);
                break; // keep the order: do not let later messages overtake this one
            }
        }

        await SampleBacklogAsync(store, cancellationToken);
        return published;
    }

    /// <summary>Publishes one message inside its producer span, and counts and times the attempt.</summary>
    private async Task PublishTracedAsync(OutboxMessage message, string? destination, CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        using var activity = OutboxTelemetry.StartPublishActivity(message, publisher.MessagingSystem, destination);
        try
        {
            // The span is Activity.Current here, so the transport propagates it to the consumers.
            await publisher.PublishAsync(message, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _telemetry.RecordFailed(activity, message, destination, timeProvider.GetElapsedTime(started), exception);
            throw;
        }

        _telemetry.RecordPublished(message, destination, timeProvider.GetElapsedTime(started));
    }

    /// <summary>Measures the backlog for the outbox gauges, at most every <see cref="OutboxOptions.MetricsInterval"/>.</summary>
    private async Task SampleBacklogAsync(IOutboxStore store, CancellationToken cancellationToken)
    {
        if (!_telemetry.BacklogObserved)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (_telemetry.BacklogSampledAtUtc is { } last && now - last < _options.MetricsInterval)
        {
            return;
        }

        _telemetry.RecordBacklog(await store.GetBacklogAsync(cancellationToken), now);
    }

    private TimeSpan Backoff(int attempt)
    {
        var seconds = _options.InitialBackoff.TotalSeconds * Math.Pow(2, Math.Min(attempt - 1, 20));
        return TimeSpan.FromSeconds(Math.Min(seconds, _options.MaxBackoff.TotalSeconds));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The outbox relay round failed; retrying")]
    private static partial void LogRoundFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing {EventName} {EventId} failed (attempt {Attempt})")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, string eventName, Guid eventId, int attempt);
}
