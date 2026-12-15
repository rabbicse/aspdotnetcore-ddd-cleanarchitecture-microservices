using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// Bounded in-memory queue between the projection (request threads) and <see cref="AnalyticsEventWriter"/>.
/// Writing never blocks a request: when the buffer is full the row is refused and the caller logs it.
/// </summary>
public sealed class AnalyticsEventBuffer(IOptions<AnalyticsOptions> options)
{
    private readonly Channel<KycEventRow> _channel = Channel.CreateBounded<KycEventRow>(
        new BoundedChannelOptions(options.Value.BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait, // with TryWrite: a full buffer refuses the row instead of waiting
            SingleReader = true,
            SingleWriter = false,
        });

    /// <summary>Queues a row. Returns false when the buffer is full (or closed).</summary>
    public bool TryWrite(KycEventRow row) => _channel.Writer.TryWrite(row);

    public ChannelReader<KycEventRow> Reader => _channel.Reader;

    /// <summary>Rows waiting to be written.</summary>
    public int Count => _channel.Reader.Count;
}
