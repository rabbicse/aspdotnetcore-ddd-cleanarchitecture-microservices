using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace Notification.Application.IntegrationEvents.Consumed;

/// <summary>
/// Placeholder for Notification's consumers: it only logs the event's name and id. Notification.Worker runs it behind
/// the idempotent inbox, so an event it has seen is marked handled.
/// </summary>
/// <remarks>
/// TODO(notification): replace it with the handlers that render the template for each event and send the email over
/// SMTP (Mailpit in compose), throwing on a failed send so the consumer retries and then dead-letters to
/// notification.dlq. Until then, a Notification.Worker connected to a real broker consumes these events without
/// sending anything.
/// </remarks>
public sealed partial class PlaceholderConsumer(ILogger<PlaceholderConsumer> logger) :
    IIntegrationEventHandler<CustomerRejectedIntegrationEvent>,
    IIntegrationEventHandler<WalletOpenedIntegrationEvent>,
    IIntegrationEventHandler<WalletToppedUpIntegrationEvent>,
    IIntegrationEventHandler<TransferCompletedIntegrationEvent>,
    IIntegrationEventHandler<TransferRejectedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalCompletedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalFailedIntegrationEvent>
{
    public Task HandleAsync(CustomerRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(WalletOpenedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(WalletToppedUpIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(TransferCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(TransferRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(WithdrawalCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(WithdrawalFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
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
