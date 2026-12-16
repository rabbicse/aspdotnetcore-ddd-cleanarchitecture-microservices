using KYC.Application.UseCases.Customers.Projections;
using Microsoft.Extensions.Logging;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// Feeds the analytics fact table: turns each customer event into a row and queues it for
/// <see cref="AnalyticsEventWriter"/>, which batches the rows into ClickHouse.
/// </summary>
/// <remarks>
/// The queue is in memory, so a full buffer or a failed batch insert loses rows (logged), and the analytics can
/// under-count. The table de-duplicates redelivered events by id. Personal data never reaches the logs or the table.
/// </remarks>
public sealed partial class AnalyticsCustomerProjection(
    AnalyticsEventBuffer buffer,
    ILogger<AnalyticsCustomerProjection> logger) : ICustomerProjection
{
    public Task ProjectAsync(CustomerProjectionContext context, CancellationToken cancellationToken)
    {
        if (KycEventRowMapper.ToRow(context) is { } row && !buffer.TryWrite(row))
        {
            LogBufferFull(logger, row.EventType, context.CustomerId);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Analytics buffer is full; {EventType} for customer {CustomerId} was not recorded")]
    private static partial void LogBufferFull(ILogger logger, string eventType, Guid customerId);
}
