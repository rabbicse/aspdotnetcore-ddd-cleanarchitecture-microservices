using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace Screening.Application.IntegrationEvents.Consumed;

/// <summary>
/// Placeholder for Screening's consumers: it only logs the event's name and id (never its payload). Screening.Worker runs it
/// behind the idempotent inbox, so an event it has seen is marked handled.
/// </summary>
/// <remarks>
/// TODO(screening): replace it with one handler per use case (screen the customer's name on created and updated, and
/// publish the customer result; screen the transfer on the request, and publish the transfer result). Until then, a
/// Screening.Worker connected to a real broker consumes these events without acting on them.
/// </remarks>
public sealed partial class PlaceholderConsumer(ILogger<PlaceholderConsumer> logger) :
    IIntegrationEventHandler<CustomerCreatedIntegrationEvent>,
    IIntegrationEventHandler<CustomerUpdatedIntegrationEvent>,
    IIntegrationEventHandler<TransferScreeningRequestedIntegrationEvent>
{
    public Task HandleAsync(CustomerCreatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(CustomerUpdatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(TransferScreeningRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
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
