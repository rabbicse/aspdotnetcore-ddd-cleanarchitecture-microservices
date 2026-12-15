using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// Background service that delivers outbox messages to the broker, oldest first. A failing message stops the round,
/// so later messages cannot overtake it, and is retried with exponential backoff until it is dead-lettered.
/// </summary>
public sealed partial class OutboxRelay(
    IServiceScopeFactory scopeFactory,
    IMessagePublisher publisher,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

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
        foreach (var message in batch)
        {
            try
            {
                await publisher.PublishAsync(message, cancellationToken);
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

        return published;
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
