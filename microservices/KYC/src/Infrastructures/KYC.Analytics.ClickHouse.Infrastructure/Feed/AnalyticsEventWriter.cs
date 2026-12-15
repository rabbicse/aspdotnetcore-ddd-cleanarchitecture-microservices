using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// Drains <see cref="AnalyticsEventBuffer"/> into the sink in batches: a batch is written when it holds
/// <see cref="AnalyticsOptions.BatchSize"/> rows or when <see cref="AnalyticsOptions.FlushInterval"/> has passed since
/// its first row. A failed insert is retried (safe: the table de-duplicates by event id) and then dropped with an
/// error log. On shutdown the rows still buffered are written once, within a few seconds.
/// </summary>
public sealed partial class AnalyticsEventWriter(
    AnalyticsEventBuffer buffer,
    IAnalyticsEventSink sink,
    IOptions<AnalyticsOptions> options,
    TimeProvider timeProvider,
    ILogger<AnalyticsEventWriter> logger) : BackgroundService
{
    private static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly AnalyticsOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<KycEventRow>(_options.BatchSize);
        try
        {
            while (await buffer.Reader.WaitToReadAsync(stoppingToken))
            {
                await FillBatchAsync(batch, stoppingToken);
                await WriteAsync(batch, stoppingToken);
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: the current batch (if any) and the rest of the buffer are written below.
        }

        while (buffer.Reader.TryRead(out var row))
        {
            batch.Add(row);
        }

        using var timeout = new CancellationTokenSource(ShutdownFlushTimeout, timeProvider);
        foreach (var chunk in batch.Chunk(_options.BatchSize))
        {
            try
            {
                await WriteAsync(chunk, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                LogBatchDropped(logger, null, chunk.Length, 0);
            }
        }
    }

    /// <summary>Takes rows until the batch is full or the flush interval has passed.</summary>
    internal async Task FillBatchAsync(List<KycEventRow> batch, CancellationToken stoppingToken)
    {
        using var window = new CancellationTokenSource(_options.FlushInterval, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, window.Token);

        while (batch.Count < _options.BatchSize)
        {
            if (buffer.Reader.TryRead(out var row))
            {
                batch.Add(row);
                continue;
            }

            try
            {
                if (!await buffer.Reader.WaitToReadAsync(linked.Token))
                {
                    return; // the buffer was closed
                }
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                return; // the flush interval elapsed
            }
        }
    }

    /// <summary>
    /// Inserts the rows, retrying a failure up to <see cref="AnalyticsOptions.MaxInsertAttempts"/> times; after that the
    /// rows are dropped and logged. Throws only <see cref="OperationCanceledException"/>.
    /// </summary>
    internal async Task WriteAsync(IReadOnlyCollection<KycEventRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await sink.InsertAsync(rows, cancellationToken);
                LogFlushed(logger, rows.Count);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (attempt < _options.MaxInsertAttempts)
            {
                LogInsertRetry(logger, exception, rows.Count, attempt);
            }
            catch (Exception exception)
            {
                LogBatchDropped(logger, exception, rows.Count, attempt);
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(attempt), timeProvider, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Wrote {RowCount} analytics rows")]
    private static partial void LogFlushed(ILogger logger, int rowCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing {RowCount} analytics rows failed (attempt {Attempt}); retrying")]
    private static partial void LogInsertRetry(ILogger logger, Exception exception, int rowCount, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dropped {RowCount} analytics rows after {Attempt} attempt(s)")]
    private static partial void LogBatchDropped(ILogger logger, Exception? exception, int rowCount, int attempt);
}
