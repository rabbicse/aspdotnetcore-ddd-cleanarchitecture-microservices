using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Screening.Search.Elasticsearch.Infrastructure.Index;

namespace Screening.Search.Elasticsearch.Infrastructure.Cdc;

/// <summary>
/// Screening.Worker's CDC consumer: reads Debezium's change topics of Screening's own tables (consumer group
/// <c>screening-indexer</c>) and applies each change to Elasticsearch (<see cref="CdcIndexer"/>).
/// </summary>
/// <remarks>
/// <para>
/// Not the event bus: these topics carry table rows, not integration events (no <c>event-name</c> header, no inbox).
/// Idempotency comes from external versioning instead: the LSN is the document version, so a redelivery or a reordered
/// change is refused by Elasticsearch and the newest state stays.
/// </para>
/// <para>
/// Delivery is at least once: an offset is stored only after its change was applied (or skipped), and stored offsets
/// are committed in the background. An Elasticsearch failure is retried <b>in place</b> with exponential backoff,
/// forever: later changes of the partition wait (per-row order is kept), nothing is dead-lettered, and the index simply
/// falls behind, which customer screening notices (it waits until the index has caught up). A message that cannot be
/// read is logged and skipped: retrying would never fix it.
/// </para>
/// </remarks>
public sealed partial class CdcIndexerService(
    CdcIndexer indexer,
    IOptions<CdcOptions> options,
    IOptions<CdcKafkaOptions> kafka,
    TimeProvider clock,
    ILogger<CdcIndexerService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // Consume() blocks: run the loop on its own thread so host startup is not held up.
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var config = new ConsumerConfig
        {
            BootstrapServers = kafka.Value.BootstrapServers,
            GroupId = settings.GroupId,
            ClientId = kafka.Value.ClientId,
            // A new group indexes the topics from the start: Debezium's snapshot, then every change since.
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
            AllowAutoCreateTopics = false,
        };

        using var consumer = new ConsumerBuilder<byte[]?, byte[]?>(config)
            .SetErrorHandler((_, error) => LogKafkaError(logger, error.Code, error.Reason))
            .Build();
        consumer.Subscribe([settings.SanctionsTopic, settings.ChecksTopic]);
        LogStarted(logger, settings.GroupId, settings.SanctionsTopic, settings.ChecksTopic);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<byte[]?, byte[]?>? result;
                try
                {
                    result = consumer.Consume(stoppingToken);
                }
                catch (ConsumeException exception) when (!exception.Error.IsFatal)
                {
                    // An unknown topic (Debezium has not created it yet) or a transient broker error: keep polling.
                    LogKafkaError(logger, exception.Error.Code, exception.Error.Reason);
                    await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                if (result?.Message is null)
                {
                    continue;
                }

                await ApplyWithRetryAsync(result, stoppingToken).ConfigureAwait(false);
                consumer.StoreOffset(result);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task ApplyWithRetryAsync(ConsumeResult<byte[]?, byte[]?> result, CancellationToken stoppingToken)
    {
        CdcChange change;
        try
        {
            change = CdcChange.Parse(result.Message.Key ?? [], result.Message.Value ?? [], result.Message.Value is null);
        }
        catch (CdcFormatException exception)
        {
            LogUnreadable(logger, exception, result.Topic, result.Partition.Value, result.Offset.Value);
            return;
        }

        var backoff = options.Value.InitialBackoff;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var outcome = await indexer.ApplyAsync(result.Topic, change, stoppingToken).ConfigureAwait(false);
                if (change.SourceTimestamp is { } committed)
                {
                    LogApplied(logger, result.Topic, change.Id, change.Operation, change.Version, outcome,
                        (long)(clock.GetUtcNow() - committed).TotalMilliseconds);
                }

                return;
            }
            catch (CdcFormatException exception)
            {
                LogUnreadable(logger, exception, result.Topic, result.Partition.Value, result.Offset.Value);
                return;
            }
            catch (SearchWriteException exception)
            {
                LogRetrying(logger, exception, result.Topic, change.Id, attempt, backoff);
                await Task.Delay(backoff, clock, stoppingToken).ConfigureAwait(false);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, options.Value.MaxBackoff.Ticks));
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "CDC indexer (group {GroupId}) reading {SanctionsTopic} and {ChecksTopic}")]
    private static partial void LogStarted(ILogger logger, string groupId, string sanctionsTopic, string checksTopic);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "CDC {Topic} {Id}: {Operation} at LSN {Lsn} -> {Outcome}, {LagMs} ms after the commit")]
    private static partial void LogApplied(
        ILogger logger, string topic, string id, CdcOperation operation, long? lsn, IndexWriteResult outcome, long lagMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "CDC message {Topic}[{Partition}]@{Offset} cannot be read; skipped")]
    private static partial void LogUnreadable(ILogger logger, Exception exception, string topic, int partition, long offset);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Indexing CDC change {Topic} {Id} failed (attempt {Attempt}); retrying in {Backoff}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string topic, string id, int attempt, TimeSpan backoff);

    [LoggerMessage(Level = LogLevel.Warning, Message = "CDC consumer: Kafka error {Code}: {Reason}")]
    private static partial void LogKafkaError(ILogger logger, ErrorCode code, string reason);
}

/// <summary>Where the CDC consumer finds Kafka (filled from <c>ConnectionStrings:Kafka</c>).</summary>
public sealed class CdcKafkaOptions
{
    public string BootstrapServers { get; set; } = string.Empty;

    public string ClientId { get; set; } = "screening-indexer";
}
