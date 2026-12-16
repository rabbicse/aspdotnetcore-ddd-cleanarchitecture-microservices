using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace Payout.Application.IntegrationEvents.Consumed;

/// <summary>
/// Placeholder for Payout's consumers: it only logs the event's name and id (never its payload). Payout.Worker runs it
/// behind the idempotent inbox, so an event it has seen is marked handled.
/// </summary>
/// <remarks>
/// TODO(payout): replace it with the handler that records the payout (idempotent on withdrawalId) and queues the
/// attempts against the fake bank. Until then, a Payout.Worker connected to a real broker consumes these events
/// without acting on them.
/// </remarks>
public sealed partial class PlaceholderConsumer(ILogger<PlaceholderConsumer> logger) :
    IIntegrationEventHandler<PayoutRequestedIntegrationEvent>
{
    public Task HandleAsync(PayoutRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    private Task LogAsync(ConsumeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        LogNotImplemented(logger, context.EventName, context.EventId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "TODO: {EventName} {EventId} received; no use case handles it yet")]
    private static partial void LogNotImplemented(ILogger logger, string eventName, Guid eventId);
}
