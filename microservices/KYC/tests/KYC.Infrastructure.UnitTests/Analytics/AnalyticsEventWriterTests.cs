using System.Collections.Concurrent;
using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class AnalyticsEventWriterTests
{
    private sealed class RecordingSink(int failures = 0) : IAnalyticsEventSink
    {
        private int _failuresLeft = failures;

        public ConcurrentQueue<KycEventRow[]> Batches { get; } = new();

        public int Calls;

        public Task InsertAsync(IReadOnlyCollection<KycEventRow> rows, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            if (Interlocked.Decrement(ref _failuresLeft) >= 0)
            {
                throw new HttpRequestException("ClickHouse is down");
            }

            Batches.Enqueue(rows.ToArray());
            return Task.CompletedTask;
        }
    }

    private static KycEventRow Row() =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Created", "Pending", "", "25-34", DateTime.UtcNow);

    private static (AnalyticsEventWriter Writer, AnalyticsEventBuffer Buffer) Create(
        IAnalyticsEventSink sink, int batchSize = 3, TimeSpan? flushInterval = null, int maxAttempts = 3)
    {
        var options = Options.Create(new AnalyticsOptions
        {
            BatchSize = batchSize,
            FlushInterval = flushInterval ?? TimeSpan.FromMilliseconds(50),
            MaxInsertAttempts = maxAttempts,
        });
        var buffer = new AnalyticsEventBuffer(options);
        var writer = new AnalyticsEventWriter(buffer, sink, options, TimeProvider.System, NullLogger<AnalyticsEventWriter>.Instance);
        return (writer, buffer);
    }

    [Fact]
    public async Task A_full_batch_is_taken_without_waiting_for_the_interval()
    {
        var (writer, buffer) = Create(new RecordingSink(), batchSize: 3, flushInterval: TimeSpan.FromMinutes(5));
        for (var i = 0; i < 5; i++)
        {
            buffer.TryWrite(Row());
        }

        var batch = new List<KycEventRow>();
        await writer.FillBatchAsync(batch, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, batch.Count);
        Assert.Equal(2, buffer.Count);
    }

    [Fact]
    public async Task A_partial_batch_is_taken_when_the_interval_elapses()
    {
        var (writer, buffer) = Create(new RecordingSink(), batchSize: 100, flushInterval: TimeSpan.FromMilliseconds(100));
        buffer.TryWrite(Row());

        var batch = new List<KycEventRow>();
        await writer.FillBatchAsync(batch, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(batch);
    }

    [Fact]
    public async Task The_running_writer_inserts_buffered_rows_in_batches()
    {
        var sink = new RecordingSink();
        var (writer, buffer) = Create(sink, batchSize: 2);
        var rows = Enumerable.Range(0, 5).Select(_ => Row()).ToList();

        await writer.StartAsync(CancellationToken.None);
        rows.ForEach(row => buffer.TryWrite(row));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (sink.Batches.Sum(batch => batch.Length) < rows.Count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await writer.StopAsync(CancellationToken.None);

        Assert.Equal(rows, sink.Batches.SelectMany(batch => batch));
        Assert.All(sink.Batches, batch => Assert.InRange(batch.Length, 1, 2));
    }

    [Fact]
    public async Task Rows_still_buffered_at_shutdown_are_written()
    {
        var sink = new RecordingSink();
        var (writer, buffer) = Create(sink, batchSize: 100, flushInterval: TimeSpan.FromMinutes(5));

        await writer.StartAsync(CancellationToken.None);
        buffer.TryWrite(Row());
        buffer.TryWrite(Row());

        // Wait until the writer holds both rows in a batch that, with a 5-minute interval, only shutdown will flush.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (buffer.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Empty(sink.Batches);
        await writer.StopAsync(CancellationToken.None);

        Assert.Equal(2, sink.Batches.Sum(batch => batch.Length));
    }

    [Fact]
    public async Task A_failed_insert_is_retried()
    {
        var sink = new RecordingSink(failures: 1);
        var (writer, _) = Create(sink, maxAttempts: 3);

        await writer.WriteAsync([Row()], CancellationToken.None);

        Assert.Equal(2, sink.Calls);
        Assert.Single(sink.Batches);
    }

    [Fact]
    public async Task A_batch_that_keeps_failing_is_dropped_without_throwing()
    {
        var sink = new RecordingSink(failures: int.MaxValue);
        var (writer, _) = Create(sink, maxAttempts: 1);

        var exception = await Record.ExceptionAsync(() => writer.WriteAsync([Row()], CancellationToken.None));

        Assert.Null(exception);
        Assert.Equal(1, sink.Calls);
        Assert.Empty(sink.Batches);
    }
}
