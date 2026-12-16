using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace Wallet.Application.IntegrationEvents.Consumed;

/// <summary>
/// Placeholder for Wallet's consumers: it only logs. Wallet.Worker runs it behind the idempotent inbox, so an event it
/// has seen is marked handled.
/// </summary>
/// <remarks>
/// TODO(wallet): replace it with one handler per use case (open the wallet on customer-verified, post or release the
/// transfer on the screening result, capture or release the withdrawal's hold on the payout result). Until then, a
/// Wallet.Worker connected to a real broker consumes these events without acting on them.
/// </remarks>
public sealed partial class PlaceholderConsumer(ILogger<PlaceholderConsumer> logger) :
    IIntegrationEventHandler<CustomerVerifiedIntegrationEvent>,
    IIntegrationEventHandler<TransferClearedIntegrationEvent>,
    IIntegrationEventHandler<TransferFlaggedIntegrationEvent>,
    IIntegrationEventHandler<PayoutSucceededIntegrationEvent>,
    IIntegrationEventHandler<PayoutFailedIntegrationEvent>
{
    public Task HandleAsync(CustomerVerifiedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(TransferClearedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(TransferFlaggedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(PayoutSucceededIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        LogAsync(context);

    public Task HandleAsync(PayoutFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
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
